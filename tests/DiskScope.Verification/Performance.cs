using System.ComponentModel;
using System.Diagnostics;
using DiskScope.Core;
using DiskScope.Windows;
using Microsoft.Win32.SafeHandles;

namespace DiskScope.Verification;

// Read-only timing of a real folder. Prints totals only; no paths or names are written.
internal static class Performance
{
    public static async Task<int> Scan(string path, int runs, int? workers = null)
    {
        Console.WriteLine($"workers {(workers?.ToString() ?? "default")} (default here: {DirectoryScanner.DefaultWorkers([Path.GetPathRoot(Path.GetFullPath(path))!])})");
        for (int run = 1; run <= runs; run++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var self = Process.GetCurrentProcess(); var user = self.UserProcessorTime; var kernel = self.PrivilegedProcessorTime;
            int gcs = GC.CollectionCount(0);
            var watch = Stopwatch.StartNew();
            var snapshot = await new DirectoryScanner { Workers = workers }.ScanAsync([path]);
            watch.Stop(); self.Refresh();
            // Publish cost alone: rebuild the same nodes and publish again.
            var rebuilt = new ScanBuilder();
            for (int i = 0; i < snapshot.Nodes.Count; i++)
            { var n = snapshot.Nodes[i]; rebuilt.Add(n.Name, n.Parent, n.IsDirectory, n.Metadata); }
            var publish = Stopwatch.StartNew(); rebuilt.Publish(DateTimeOffset.Now); publish.Stop();
            Console.WriteLine($"  cpu user {(self.UserProcessorTime - user).TotalSeconds:N1} s · kernel {(self.PrivilegedProcessorTime - kernel).TotalSeconds:N1} s · " +
                $"gen0 GCs {GC.CollectionCount(0) - gcs} · publish alone {publish.Elapsed.TotalSeconds:N2} s");
            var t = snapshot.Total;
            Console.WriteLine($"scan {run}: {watch.Elapsed.TotalSeconds:N2} s · entries {snapshot.Nodes.Count:N0} · files {t.FileCount:N0} · " +
                $"logical {t.LogicalBytes:N0} · allocated {t.AllocatedBytes:N0} · unknownL {t.UnknownLogical:N0} · unknownA {t.UnknownAllocation:N0} · " +
                $"issues {t.IssueCount:N0} · aliases {snapshot.AliasCount:N0} · {snapshot.Nodes.Count / watch.Elapsed.TotalSeconds:N0} entries/s · " +
                $"peak WS {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576:N0} MiB");
        }
        return 0;
    }

    // Single-thread cost of each native call type over a real tree (time per call).
    public static int Operations(string path)
    {
        path = PathPolicy.Normalize(path);
        var totals = new Dictionary<string, (long Ticks, long Calls)>();
        T Time<T>(string name, Func<T> call)
        {
            long start = Stopwatch.GetTimestamp(); try { return call(); }
            finally { var t = totals.GetValueOrDefault(name); totals[name] = (t.Ticks + Stopwatch.GetTimestamp() - start, t.Calls + 1); }
        }
        byte[] buffer = new byte[64 * 1024], basic = new byte[40], standard = new byte[24], id = new byte[24], streams = new byte[64 * 1024];
        byte[] vcn = new byte[8], extent = new byte[32];
        var pending = new Stack<string>(); pending.Push(path); var watch = Stopwatch.StartNew();
        while (pending.TryPop(out string? current))
        {
            SafeFileHandle directory;
            try { directory = Time("open dir (path, list)", () => NativeMethods.Open(current, enumerate: true)); }
            catch (Win32Exception) { continue; }
            using (directory)
            {
                var entries = new List<DirectoryEntry>();
                try
                {
                    while (Time("enumerate call", () => NativeMethods.GetFileInformationByHandleEx(directory, 14, buffer, (uint)buffer.Length)))
                        entries.AddRange(DirectoryEnumeration.Parse(buffer, buffer.Length, 68));
                }
                catch (InvalidDataException) { }
                foreach (var entry in entries)
                {
                    if ((entry.Attributes & WindowsMetadataReader.SkipAttributes) != 0) continue;
                    string kind = entry.IsDirectory ? "dir" : "file";
                    SafeFileHandle child;
                    try { child = Time($"open {kind} (relative)", () => NativeMethods.OpenRelative(directory, entry.Name)); }
                    catch (Win32Exception) { continue; }
                    Time("query basic", () => NativeMethods.GetFileInformationByHandleEx(child, 0, basic, 40));
                    Time("query standard", () => NativeMethods.GetFileInformationByHandleEx(child, 1, standard, 24));
                    Time("query file id", () => NativeMethods.GetFileInformationByHandleEx(child, 18, id, 24));
                    bool hasStreams = Time("query streams", () => NativeMethods.GetFileInformationByHandleEx(child, 7, streams, (uint)streams.Length));
                    if (hasStreams && !entry.IsDirectory)
                        Time("fsctl retrieval", () => NativeMethods.DeviceIoControl(child, 0x90073, vcn, 8, extent, 32, out _, 0));
                    Time($"close {kind}", () => { child.Dispose(); return 0; });
                    if (entry.IsDirectory)
                    {
                        try { Time("open dir (relative, list)", () => NativeMethods.OpenRelative(directory, entry.Name, enumerate: true)).Dispose(); }
                        catch (Win32Exception ex) { string key = $"list open refused {ex.NativeErrorCode}"; totals[key] = (0, totals.GetValueOrDefault(key).Calls + 1); }
                        pending.Push(Path.Combine(current, entry.Name));
                    }
                }
            }
        }
        Console.WriteLine($"total {watch.Elapsed.TotalSeconds:N2} s");
        foreach (var (name, (ticks, calls)) in totals.OrderByDescending(t => t.Value.Ticks))
            Console.WriteLine($"{name,-26} {ticks * 1.0 / Stopwatch.Frequency,7:N2} s · {calls,9:N0} calls · {ticks * 1e6 / Stopwatch.Frequency / calls,6:N1} µs/call");
        return 0;
    }

    public static int Breakdown(string path)
    {
        path = PathPolicy.Normalize(path);
        foreach (string stage in new[] { "enumerate", "open", "open-rel", "inspect" })
        {
            var watch = Stopwatch.StartNew(); var reader = new WindowsMetadataReader();
            byte[] buffer = new byte[64 * 1024]; long entries = 0, failures = 0;
            var pending = new Stack<string>(); pending.Push(path);
            while (pending.TryPop(out string? current))
            {
                try
                {
                    using var handle = NativeMethods.Open(current, enumerate: true);
                    foreach (var entry in DirectoryEnumeration.Full(handle, CancellationToken.None, buffer))
                    {
                        entries++;
                        string child = Path.Combine(current, entry.Name);
                        bool skip = (entry.Attributes & WindowsMetadataReader.SkipAttributes) != 0;
                        if (!skip && stage != "enumerate")
                        {
                            try
                            {
                                using var file = stage == "open-rel" ? NativeMethods.OpenRelative(handle, entry.Name) : NativeMethods.Open(child);
                                if (stage == "inspect") reader.Inspect(file, child, out _, out _);
                            }
                            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidDataException) { failures++; }
                        }
                        if (entry.IsDirectory && !skip) pending.Push(child);
                    }
                }
                catch (Exception ex) when (ex is Win32Exception or IOException or InvalidDataException) { failures++; }
            }
            Console.WriteLine($"{stage,-10} {watch.Elapsed.TotalSeconds,7:N2} s · entries {entries:N0} · failures {failures:N0}");
        }
        return 0;
    }
}
