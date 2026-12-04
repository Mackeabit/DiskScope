using System.Diagnostics;
using System.Text.Json;
using DiskScope.Core;
using DiskScope.Windows;

namespace DiskScope.Verification;

internal static class Benchmarks
{
    public static async Task<int> Run()
    {
        string output = Path.GetFullPath(Path.Combine("artifacts", "benchmarks", DateTime.Now.ToString("yyyyMMdd-HHmmss")));
        Directory.CreateDirectory(output);
        string root = Path.Combine(output, "fixture"); Directory.CreateDirectory(root);
        // A bounded NTFS fixture; creation is outside the scan measurement and nothing is deleted.
        for (int d = 0; d < 100; d++)
        {
            string directory = Path.Combine(root, $"folder-{d:D3}"); Directory.CreateDirectory(directory);
            for (int f = 0; f < 100; f++)
            {
                string path = Path.Combine(directory, $"file-{f:D3}.bin");
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                stream.Write(new byte[f % 2 == 0 ? 100 : 8192]);
            }
        }
        var scans = new List<object>();
        for (int run = 0; run < 3; run++)
        {
            var watch = Stopwatch.StartNew(); var result = await new DirectoryScanner().ScanAsync([root]);
            long ms = watch.ElapsedMilliseconds;
            if (result.Total.LogicalBytes != 41460000 || result.Total.AllocatedBytes != 40960000 || result.Total.FileCount != 10000 || result.Total.IssueCount != 0)
                throw new InvalidDataException("Benchmark fixture accounting failed: " + result.Total);
            scans.Add(new { run = run + 1, elapsedMs = ms, result.Total, peakWorkingSet = Process.GetCurrentProcess().PeakWorkingSet64 });
            Console.WriteLine($"scan {run + 1}: {ms} ms · 10000 files / 101 directories");
        }
        using var cancellation = new CancellationTokenSource();
        var cancelWatch = Stopwatch.StartNew(); long requestedAt = -1;
        var cancelProgress = new SynchronousProgress(p => { if (p.Entries >= 500 && !cancellation.IsCancellationRequested) { requestedAt = cancelWatch.ElapsedMilliseconds; cancellation.Cancel(); } });
        var partial = await new DirectoryScanner().ScanAsync([root], cancelProgress, cancellation.Token);
        long cleanupMs = cancelWatch.ElapsedMilliseconds - requestedAt;
        if (!partial.Cancelled || partial.Total.FileCount >= 10000 || requestedAt < 0) throw new InvalidDataException("Benchmark cancellation failed.");
        Console.WriteLine($"scan cancellation worker cleanup: {cleanupMs} ms");

        var synthetic = new List<object>();
        for (int run = 0; run < 3; run++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var watch = Stopwatch.StartNew();
            var snapshot = DiskScope.TestSupport.SyntheticData.Million(); long buildMs = watch.ElapsedMilliseconds;
            watch.Restart(); var all = SnapshotQuery.Find(snapshot, 0, QueryScope.LargestFiles); long sortMs = watch.ElapsedMilliseconds;
            watch.Restart(); var found = SnapshotQuery.Find(snapshot, 0, QueryScope.Folder, "file-0009", ".bin"); long searchMs = watch.ElapsedMilliseconds;
            watch.Restart(); var tiles = TreemapLayout.Create(TreemapLayout.Weights(snapshot, 0, SizeMetric.Allocated), 1000, 700); long layoutMs = watch.ElapsedMilliseconds;
            if (all.Length != 1000000 || found.Length != 100000 || tiles.Length > 256 || tiles.Sum(t => t.Item.Bytes) != snapshot.Total.AllocatedBytes)
                throw new InvalidDataException("Million-entry query / layout invariant failed.");
            synthetic.Add(new { run = run + 1, nodes = snapshot.Nodes.Count, buildMs, sortMs, searchMs, layoutMs,
                tiles = tiles.Length, managedBytes = GC.GetTotalMemory(false), peakWorkingSet = Process.GetCurrentProcess().PeakWorkingSet64 });
            Console.WriteLine($"synthetic {run + 1}: build {buildMs}, sort {sortMs}, search {searchMs}, layout {layoutMs} ms");
        }
        var report = new { date = DateTimeOffset.Now, os = Environment.OSVersion.VersionString,
            framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            note = "Release x64; ordinary user; warm cache after fixture creation; antivirus unchanged, impact not isolated; synthetic timings are not filesystem scan or UI interaction timings.",
            fixture = new { root, files = 10000, directories = 101, resident100ByteFiles = 5000, normal8192ByteFiles = 5000 },
            scans, cancellation = new { requestedAtMs = requestedAt, workerCleanupMs = cleanupMs, partial.Total }, synthetic };
        File.WriteAllText(Path.Combine(output, "report.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Report: " + Path.Combine(output, "report.json")); return 0;
    }
    private sealed class SynchronousProgress(Action<ScanProgress> callback) : IProgress<ScanProgress>
    { public void Report(ScanProgress value) => callback(value); }
}
