using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using DiskScope.Core;
using DiskScope.Windows;

namespace DiskScope.Verification;

internal static class Program
{
    private static readonly List<object> checks = [];
    private static int failures;
    private static bool compatibility;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static DirectoryScanner Scanner() => compatibility
        ? new(DirectoryEnumeration.Compatible, DirectoryEnumeration.Compatible) : new();

    private static async Task<int> Main(string[] args)
    {
        if (args is ["--benchmark"]) return await Benchmarks.Run();
        if (args is ["--perf", var perfPath]) return await Performance.Scan(perfPath, 2);
        if (args is ["--perf", var perfPathRuns, var runs]) return await Performance.Scan(perfPathRuns, int.Parse(runs));
        if (args is ["--perf", var perfPathWorkers, var workerRuns, var workers])
            return await Performance.Scan(perfPathWorkers, int.Parse(workerRuns), int.Parse(workers));
        if (args is ["--perf-breakdown", var breakdownPath]) return Performance.Breakdown(breakdownPath);
        if (args is ["--perf-ops", var opsPath]) return Performance.Operations(opsPath);
        compatibility = args is ["--compatibility"];
        if (args is ["--scan", var path])
        {
            var result = await Scanner().ScanAsync([path]);
            Console.WriteLine(JsonSerializer.Serialize(Describe(result), Json)); return 0;
        }
        string output = Path.GetFullPath(Path.Combine("artifacts", "verification", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")));
        Directory.CreateDirectory(output);
        var watch = Stopwatch.StartNew();
        bool elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        Console.WriteLine($"Fixture: {output}\nElevated: {elevated}");
        try
        {
            Check("ordinary user token", !elevated, elevated);
            await BasicFixture(output);
            await SpecialFixture(output);
            await FailureFixtures(output);
            await DirectoryEnumerationRegression.Run(output, Check);
            CoreAccounting();
            AccountingRegression.Run(Check);
            LayoutAndQuery();
            await CancellationFixture(output);
        }
        catch (Exception ex) { Check("unhandled fixture error", false, ex.ToString()); }
        var report = new { date = DateTimeOffset.Now, os = Environment.OSVersion.VersionString,
            framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, elevated, compatibility,
            elapsedMs = watch.ElapsedMilliseconds, peakWorkingSet = Process.GetCurrentProcess().PeakWorkingSet64,
            failures, fixtureRoot = output, checks, pending = new[] {
                "Cloud provider no-hydration fixture", "Windows 11", "Clean-machine package", "Screen reader / DPI / high contrast" } };
        File.WriteAllText(Path.Combine(output, "report.json"), JsonSerializer.Serialize(report, Json));
        Console.WriteLine($"RESULT: {(failures == 0 ? "PASS" : "FAIL")} ({failures} failures) · {watch.ElapsedMilliseconds} ms");
        return failures == 0 ? 0 : 1;
    }

    private static async Task BasicFixture(string output)
    {
        string root = Path.Combine(output, "basic"); Directory.CreateDirectory(Path.Combine(root, "A")); Directory.CreateDirectory(Path.Combine(root, "B"));
        string first = Path.Combine(root, "A", "원본.bin"), alias = Path.Combine(root, "B", "하드링크.bin"), other = Path.Combine(root, "둘째.bin");
        Write(first, 12345); Write(other, 65536); FixtureNative.HardLink(alias, first);
        var snapshot = await Scanner().ScanAsync([root, Path.Combine(root, "A"), root]);
        long allocation = Round(12345, FixtureNative.ClusterSize(Path.GetPathRoot(root)!)) + Round(65536, FixtureNative.ClusterSize(Path.GetPathRoot(root)!));
        Check("logical names / overlap exclusion", snapshot.Total.LogicalBytes == 90226 && snapshot.Total.FileCount == 3 && snapshot.Roots.Count == 1, Describe(snapshot));
        Check("unique physical allocation", snapshot.Total.AllocatedBytes == allocation && snapshot.Total.UnknownAllocation == 0, new { expected = allocation, actual = snapshot.Total });
        int a = Find(snapshot, first), b = Find(snapshot, alias);
        Check("hardlink identity / deterministic owner", snapshot.Nodes[a].Metadata.Identity == snapshot.Nodes[b].Metadata.Identity &&
            snapshot.Nodes[a].Metadata.LinkCount == 2 && snapshot.AllocationOwner(b) == a && snapshot.OwnedAllocation(b) == 0 && snapshot.AliasCount == 1,
            new { first = snapshot.Nodes[a], alias = snapshot.Nodes[b], owner = snapshot.PathOf(snapshot.AllocationOwner(b)) });
        Check("parent allocation sums", snapshot.Roots.All(r => snapshot.Totals(r).AllocatedBytes ==
            snapshot.Children(r).Sum(c => snapshot.Totals(c).AllocatedBytes) + snapshot.OwnedAllocation(r)), snapshot.Total);
        File.WriteAllText(Path.Combine(output, "basic-snapshot.json"), JsonSerializer.Serialize(Describe(snapshot), Json));
        var caseRoots = await Scanner().ScanAsync([root.ToUpperInvariant(), Path.Combine(root, "A"), root]);
        Check("case-variant overlapping roots", caseRoots.Roots.Count == 1 && caseRoots.Total.LogicalBytes == 90226 && caseRoots.Total.IssueCount == 0, Describe(caseRoots));
    }

    private static async Task SpecialFixture(string output)
    {
        string root = Path.Combine(output, "special"); Directory.CreateDirectory(root);
        string resident = Path.Combine(root, "한글-🙂.txt"), sparse = Path.Combine(root, "sparse.bin"), compressed = Path.Combine(root, "compressed.bin"), ads = Path.Combine(root, "streams.bin");
        Write(resident, 1);
        using (var stream = new FileStream(sparse, FileMode.CreateNew, FileAccess.ReadWrite))
        { FixtureNative.Control(stream.SafeFileHandle, 0x900C4); stream.SetLength(8 * 1024 * 1024); }
        using (var stream = new FileStream(compressed, FileMode.CreateNew, FileAccess.ReadWrite))
        { FixtureNative.Control(stream.SafeFileHandle, 0x9C040, [1, 0]); byte[] contents = new byte[1024 * 1024]; Array.Fill(contents, (byte)65); stream.Write(contents); stream.Flush(true); }
        Write(ads, 2048); Write(ads + ":large", 7000); Write(ads + ":tiny", 1);
        string directory = Path.Combine(root, "directory-stream"); Directory.CreateDirectory(directory); Write(directory + ":data", 5000);
        string longDir = root;
        for (int i = 0; i < 5; i++) longDir = Path.Combine(longDir, new string((char)('a' + i), 70));
        Directory.CreateDirectory(longDir); string longFile = Path.Combine(longDir, "긴이름.bin"); Write(longFile, 5000);
        string junction = Path.Combine(root, "cycle"); FixtureNative.Junction(junction, root);
        var snapshot = await Scanner().ScanAsync([root]);
        int cluster = FixtureNative.ClusterSize(Path.GetPathRoot(root)!);
        VerifyFile(snapshot, resident, 1, 0, "resident / Unicode");
        VerifyFile(snapshot, sparse, 8 * 1024 * 1024, 0, "sparse hole");
        VerifyFile(snapshot, longFile, 5000, Round(5000, cluster), "long path");
        VerifyFile(snapshot, ads, 9049, Round(2048, cluster) + Round(7000, cluster), "alternate streams including resident stream");
        VerifyFile(snapshot, directory, 5000, Round(5000, cluster), "directory named stream");
        long compressedAllocation = FixtureNative.Allocation(compressed);
        VerifyFile(snapshot, compressed, 1024 * 1024, compressedAllocation, "compressed allocation / independent API");
        Check("compressed fixture reduces allocation", compressedAllocation > 0 && compressedAllocation < 1024 * 1024, compressedAllocation);
        Check("compressed static 4 KiB-cluster expectation", cluster != 4096 || compressedAllocation == 65536, new { cluster, compressedAllocation });
        int cycle = Find(snapshot, junction);
        Check("junction cycle is visible and not followed", snapshot.Nodes[cycle].Metadata.State.HasFlag(EntryState.ReparseSkipped) && !snapshot.Children(cycle).Any(), snapshot.Nodes[cycle]);
        var rootThroughLink = await Scanner().ScanAsync([Path.Combine(junction, "directory-stream")]);
        Check("ancestor reparse refused", rootThroughLink.Total.FileCount == 0 && rootThroughLink.Total.IssueCount > 0, Describe(rootThroughLink));
        long expectedLogical = 1 + 8 * 1024 * 1024 + 1024 * 1024 + 9049 + 5000 + 5000;
        long expectedAllocation = Round(5000, cluster) * 2 + Round(2048, cluster) + Round(7000, cluster) + compressedAllocation;
        Check("special known totals / explicit unknown link", snapshot.Total.LogicalBytes == expectedLogical && snapshot.Total.AllocatedBytes == expectedAllocation &&
            snapshot.Total.UnknownAllocation == 1 && snapshot.Total.UnknownLogical == 1, new { expectedLogical, expectedAllocation, actual = Describe(snapshot) });
        File.WriteAllText(Path.Combine(output, "special-snapshot.json"), JsonSerializer.Serialize(Describe(snapshot), Json));
    }

    private static async Task FailureFixtures(string output)
    {
        string denied = Path.Combine(output, "denied"); Directory.CreateDirectory(denied); Write(Path.Combine(denied, "private.bin"), 1234);
        var info = new DirectoryInfo(denied);
        string originalDacl = info.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        DirectorySecurity modified = info.GetAccessControl(); modified.AddAccessRule(rule);
        try
        {
            info.SetAccessControl(modified);
            var snapshot = await Scanner().ScanAsync([denied]);
            Check("access denied remains incomplete", snapshot.Nodes[0].Metadata.State.HasFlag(EntryState.Denied) && snapshot.Total.FileCount == 0 &&
                snapshot.Total.UnknownLogical == 1 && snapshot.Total.UnknownAllocation == 1, Describe(snapshot));
        }
        finally
        {
            // Persist writes only modified sections. An untouched GetAccessControl()
            // result is not sufficient to restore the original DACL.
            var restored = new DirectorySecurity();
            restored.SetSecurityDescriptorSddlForm(originalDacl, AccessControlSections.Access);
            info.SetAccessControl(restored);
        }
        Check("fixture permissions restored", info.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access) == originalDacl &&
            Directory.GetFiles(denied).Length == 1);
        var missing = await Scanner().ScanAsync([Path.Combine(output, "does-not-exist")]);
        Check("missing root is explicit", missing.Nodes[0].Metadata.State.HasFlag(EntryState.Missing) && missing.Total.UnknownAllocation == 1, Describe(missing));
        bool rejected = false;
        try { await Scanner().ScanAsync([@"\\server\share"]); } catch (ArgumentException) { rejected = true; }
        Check("UNC excluded", rejected);
    }

    private static void CoreAccounting()
    {
        var id = new FileIdentity(1, 2, 3); var metadata = new FileMetadata(10, 10, 4096, id, 2, 1, EntryState.Complete);
        var b = new ScanBuilder(); b.Add(@"C:\z", -1, false, metadata); b.Add(@"C:\a", -1, false, metadata);
        var s = b.Publish(DateTimeOffset.Now);
        Check("owner independent of scan order", s.AllocationOwner(0) == 1 && s.Total.AllocatedBytes == 4096 && s.Total.LogicalBytes == 20);
        b.Update(1, metadata with { LogicalBytes = 20, AllocatedBytes = 8192 }); s = b.Publish(DateTimeOffset.Now);
        Check("changed hardlink metadata invalidates physical group", s.Total.AllocatedBytes == 0 && s.Total.UnknownAllocation == 2 &&
            s.Nodes.All(n => n.Metadata.State.HasFlag(EntryState.Changed)), s.Total);
        var unknown = new ScanBuilder(); unknown.Add("unknown", -1, false, metadata with { Identity = null });
        Check("unknown identity excluded from unique allocation", unknown.Publish(DateTimeOffset.Now).Total.UnknownAllocation == 1);
        var volumes = new ScanBuilder(); volumes.Add("a", -1, false, metadata); volumes.Add("b", -1, false, metadata with { Identity = id with { Volume = 2 } });
        Check("identity includes volume", volumes.Publish(DateTimeOffset.Now).Total.AllocatedBytes == 8192);
        bool overflow = false; var huge = new ScanBuilder();
        huge.Add("a", -1, false, metadata with { LogicalBytes = long.MaxValue }); huge.Add("b", -1, false, metadata);
        try { huge.Publish(DateTimeOffset.Now); } catch (OverflowException) { overflow = true; }
        Check("64-bit sums checked", overflow);
        bool negative = false;
        try { new ScanBuilder().Add("negative", -1, false, metadata with { AllocatedBytes = -1 }); } catch (ArgumentOutOfRangeException) { negative = true; }
        Check("negative metadata rejected", negative);
    }

    private static async Task CancellationFixture(string output)
    {
        string root = Path.Combine(output, "cancellation"); Directory.CreateDirectory(root);
        for (int i = 0; i < 1000; i++) Write(Path.Combine(root, $"{i:D4}.bin"), 100);
        using var cancel = new CancellationTokenSource(); var watch = Stopwatch.StartNew();
        var progress = new InlineProgress(_ => cancel.Cancel());
        var snapshot = await Scanner().ScanAsync([root], progress, cancel.Token);
        Check("cancellation returns partial snapshot / worker closes", snapshot.Cancelled && snapshot.Total.FileCount < 1000 && watch.ElapsedMilliseconds < 1000,
            new { elapsedMs = watch.ElapsedMilliseconds, snapshot.Total, snapshot.Cancelled });
    }
    private static void LayoutAndQuery()
    {
        var builder = new ScanBuilder();
        builder.Add(@"C:\fixture", -1, true, new(0, 5000, 8192, new(1, 1, 0), 1, 1, EntryState.Complete));
        for (int i = 0; i < 1000; i++)
            builder.Add($"item-{i:D4}.bin", 0, false, new(100, 100, i < 2 ? 4096 : 0, new(1, (ulong)(i < 2 ? 2 : i + 2), 0),
                i < 2 ? 2u : 1u, 1, EntryState.Complete));
        var snapshot = builder.Publish(DateTimeOffset.Now);
        var weights = TreemapLayout.Weights(snapshot, 0, SizeMetric.Allocated);
        Check("physical treemap / directory stream sums", weights.Sum(x => x.Bytes) == snapshot.Total.AllocatedBytes && weights.Length == 2);
        var logical = TreemapLayout.Weights(snapshot, 0, SizeMetric.Logical);
        var tiles = TreemapLayout.Create(logical, 800, 600);
        Check("tiny tiles grouped without losing bytes", tiles.Length <= 256 && tiles.Any(t => t.Item.NodeId < 0) && tiles.Sum(t => t.Item.Bytes) == snapshot.Total.LogicalBytes);
        Check("treemap area and bounds", Math.Abs(tiles.Sum(t => t.Width * t.Height) - 480000) < 0.01 &&
            tiles.All(t => t.X >= 0 && t.Y >= 0 && t.Width > 0 && t.Height > 0 && t.X + t.Width <= 800.001 && t.Y + t.Height <= 600.001));
        bool disjoint = true;
        for (int i = 0; i < tiles.Length; i++) for (int j = i + 1; j < tiles.Length; j++)
            if (Math.Min(tiles[i].X + tiles[i].Width, tiles[j].X + tiles[j].Width) - Math.Max(tiles[i].X, tiles[j].X) > 0.001 &&
                Math.Min(tiles[i].Y + tiles[i].Height, tiles[j].Y + tiles[j].Height) - Math.Max(tiles[i].Y, tiles[j].Y) > 0.001) disjoint = false;
        Check("treemap tiles do not overlap", disjoint);
        int[] found = SnapshotQuery.Find(snapshot, 0, QueryScope.LargestFiles, "item-00", ".bin");
        Check("search / extension / size ordering", found.Length == 100 && found[0] == 1);
        Check("logical names retain zero-allocation aliases", SnapshotQuery.Find(snapshot, 0, QueryScope.Folder).Length == 1000);
    }
    private static void Write(string path, int length) { using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write); stream.Write(new byte[length]); }
    private static long Round(long size, int cluster) => checked((size + cluster - 1) / cluster * cluster);
    private static int Find(ScanSnapshot snapshot, string path) => Enumerable.Range(0, snapshot.Nodes.Count).Single(i => snapshot.PathOf(i) == path);
    private static void VerifyFile(ScanSnapshot snapshot, string path, long logical, long allocation, string name)
    { var m = snapshot.Nodes[Find(snapshot, path)].Metadata; Check(name, m.LogicalBytes == logical && m.AllocatedBytes == allocation, new { expectedLogical = logical, expectedAllocation = allocation, actual = m }); }
    private static object Describe(ScanSnapshot s) => new { s.Total, s.AliasCount, s.Cancelled, entries = s.Nodes.Count,
        nodes = s.Nodes.Select((n, i) => new { path = s.PathOf(i), n.Metadata, totals = s.Totals(i), owner = s.AllocationOwner(i) }).ToArray() };
    private static void Check(string name, bool passed, object? evidence = null)
    { checks.Add(new { name, passed, evidence }); if (!passed) failures++; Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}" + (passed ? "" : "\n" + JsonSerializer.Serialize(evidence, Json))); }
    private sealed class InlineProgress(Action<ScanProgress> callback) : IProgress<ScanProgress>
    { public void Report(ScanProgress value) => callback(value); }
}
