using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using DiskScope.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DiskScope.App;

// Explicit opt-in diagnostic route; excluded from normal/published builds.
// Stores aggregate measurements, never the drive's paths or file inventory.
public sealed partial class MainWindow
{
    private LiveRun? liveRun;
    private static readonly JsonSerializerOptions LiveJson = new() { WriteIndented = true };
    private sealed class LiveRun(string name)
    {
        public string Name { get; } = name;
        public long Started = Stopwatch.GetTimestamp(), WorkerFinished, DrawRequested;
        public readonly List<double> QueueMs = [], DrawMs = [];
        public readonly List<object> Actions = [];
        public long PeakWorkingSet, PeakPrivateBytes, PeakManagedBytes;
        public int LastEntries, LastDirectories;
        public double LastTraversalMs;
    }

    private void ObserveVerificationScan(Task<ScanSnapshot> task)
    {
        var run = liveRun;
        if (run is null) return;
        _ = task.ContinueWith(_ => Interlocked.Exchange(ref run.WorkerFinished, Stopwatch.GetTimestamp()),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    private void RecordVerificationDraw()
    {
        if (liveRun is { DrawRequested: > 0 } run)
        {
            run.DrawMs.Add(Stopwatch.GetElapsedTime(run.DrawRequested).TotalMilliseconds);
            run.DrawRequested = 0;
        }
    }
    private static object Latencies(List<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return new { samples = sorted.Length, p50Ms = Percentile(.50), p95Ms = Percentile(.95),
            p99Ms = Percentile(.99), maximumMs = sorted.LastOrDefault(), over100Ms = sorted.Count(x => x > 100) };
        double Percentile(double fraction) => sorted.Length == 0 ? -1 : sorted[(int)Math.Floor((sorted.Length - 1) * fraction)];
    }

    private async Task RunLiveDriveVerification(string root, string output)
    {
        output = Path.GetFullPath(output); Directory.CreateDirectory(output);
        using var identity = WindowsIdentity.GetCurrent();
        bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        if (elevated) throw new InvalidOperationException("Live verification requires an ordinary, non-elevated token.");
        var reports = new List<object>();
        try
        {
            foreach (string name in new[] { "cancel", "full-1", "full-2" })
            {
                if (closed) break;
                Title = $"DiskScope · C: 일반 권한 검증 · {name}";
                suppressFilters = true; Search.Text = Extension.Text = ""; ScopeChoice.SelectedIndex = 0;
                MetricChoice.SelectedIndex = 0; suppressFilters = false;
                var run = liveRun = new LiveRun(name);
                using var process = Process.GetCurrentProcess();
                process.Refresh();
                long initialWorkingSet = process.WorkingSet64, initialPrivateBytes = process.PrivateMemorySize64;
                double initialCpuMs = process.TotalProcessorTime.TotalMilliseconds;
                int initialHandles = process.HandleCount, initialDraws = verificationDraws;
                using var stop = new CancellationTokenSource();
                var monitor = Task.Run(async () =>
                {
                    int sample = 0;
                    while (!stop.IsCancellationRequested)
                    {
                        process.Refresh();
                        run.PeakWorkingSet = Math.Max(run.PeakWorkingSet, process.WorkingSet64);
                        run.PeakPrivateBytes = Math.Max(run.PeakPrivateBytes, process.PrivateMemorySize64);
                        run.PeakManagedBytes = Math.Max(run.PeakManagedBytes, GC.GetTotalMemory(false));
                        lock (progressGate)
                            if (latestProgress is { } progress)
                            { run.LastEntries = progress.Entries; run.LastDirectories = progress.Directories; run.LastTraversalMs = progress.Elapsed.TotalMilliseconds; }
                        long requested = Stopwatch.GetTimestamp();
                        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        if (!DispatcherQueue.TryEnqueue(() =>
                        {
                            run.QueueMs.Add(Stopwatch.GetElapsedTime(requested).TotalMilliseconds);
                            if (run.DrawRequested == 0) { run.DrawRequested = requested; Map.Invalidate(); }
                            ack.TrySetResult();
                        })) break;
                        await ack.Task;
                        if (++sample % 50 == 0)
                            await File.WriteAllTextAsync(Path.Combine(output, "progress.json"), JsonSerializer.Serialize(new
                            {
                                name, elapsedSeconds = Stopwatch.GetElapsedTime(run.Started).TotalSeconds,
                                entries = run.LastEntries, directories = run.LastDirectories,
                                workingSet = process.WorkingSet64, privateBytes = process.PrivateMemorySize64,
                                run.PeakWorkingSet, workerFinished = Interlocked.Read(ref run.WorkerFinished) != 0
                            }, LiveJson));
                        await Task.Delay(100);
                    }
                });
                long cancelRequested = 0, cancelAcknowledged = 0;
                string? cancelStatus = null;
                var actions = Task.Run(async () =>
                {
                    if (name == "cancel")
                    {
                        await Task.Delay(5000);
                        cancelRequested = Stopwatch.GetTimestamp();
                        await Dispatch(() =>
                        {
                            OnCancelScan(this, new RoutedEventArgs());
                            cancelStatus = Model.Status; cancelAcknowledged = Stopwatch.GetTimestamp();
                        });
                    }
                    else
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            await Task.Delay(5000);
                            if (stop.IsCancellationRequested) break;
                            int step = i; long requested = Stopwatch.GetTimestamp();
                            await Dispatch(() =>
                            {
                                bool duringScan = Model.IsScanning;
                                if (step == 0) Root.RequestedTheme = ElementTheme.Dark;
                                if (step == 1) AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1280, 850));
                                if (step == 2)
                                { Root.RequestedTheme = ElementTheme.Default; AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1420, 940)); }
                                Map.Invalidate();
                                run.Actions.Add(new { step, duringScan, requestToHandlerMs = Stopwatch.GetElapsedTime(requested).TotalMilliseconds });
                            });
                        }
                    }
                });
                PathBox.Text = root;
                await StartScan();
                long uiFinished = Stopwatch.GetTimestamp();
                // More than two progress ticks: a late tick must not restore "scanning".
                await Task.Delay(500);
                string finalStatus = Model.Status;
                stop.Cancel(); await monitor; await actions;
                liveRun = null;
                process.Refresh();
                var data = snapshot ?? throw new InvalidOperationException("No scan result was published.");
                int visibleContainers = Enumerable.Range(0, Entries.Items.Count).Count(i => Entries.ContainerFromIndex(i) is not null);
                var textBlocks = VisualText(Entries).Where(t => t.Text.Contains("GiB") && t.Text.Contains("미확인")).ToArray();
                var analysis = await Task.Run(() => Summarize(data));
                long workerFinished = Interlocked.Read(ref run.WorkerFinished);
                object? cancel = cancelRequested == 0 ? null : new
                {
                    requestAtMs = Stopwatch.GetElapsedTime(run.Started, cancelRequested).TotalMilliseconds,
                    acknowledgementMs = Stopwatch.GetElapsedTime(cancelRequested, cancelAcknowledged).TotalMilliseconds,
                    workerAndAccountingMs = Stopwatch.GetElapsedTime(cancelRequested, workerFinished).TotalMilliseconds,
                    partialUiMs = Stopwatch.GetElapsedTime(cancelRequested, uiFinished).TotalMilliseconds,
                    statusAcknowledged = cancelStatus?.StartsWith("취소 요청됨") == true
                };
                bool expectedState = name == "cancel" ? data.Cancelled && finalStatus.StartsWith("취소 후 작업 종료") :
                    !data.Cancelled && finalStatus.StartsWith("스캔 완료");
                var report = new
                {
                    name, date = DateTimeOffset.Now, root, elevated, os = Environment.OSVersion.VersionString,
                    runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                    appSdk = "2.5.1", cache = "Not flushed; user previously scanned C:. Sequential runs, antivirus unchanged and not isolated.",
                    measurement = "Release x64 real WinUI app; UI queue and invalidation-to-Draw probes, not native mouse-to-present latency. Memory sampled every ~100ms; process high-water is cumulative. Previous snapshot remains available during rescan.",
                    workerWallMs = Stopwatch.GetElapsedTime(run.Started, workerFinished).TotalMilliseconds,
                    traversalLastReportMs = run.LastTraversalMs,
                    scanAndUiWallMs = Stopwatch.GetElapsedTime(run.Started, uiFinished).TotalMilliseconds,
                    cpuMs = process.TotalProcessorTime.TotalMilliseconds - initialCpuMs,
                    memory = new { initialWorkingSet, initialPrivateBytes, run.PeakWorkingSet, run.PeakPrivateBytes, run.PeakManagedBytes,
                        finalWorkingSet = process.WorkingSet64, finalPrivateBytes = process.PrivateMemorySize64,
                        processPeakWorkingSet = process.PeakWorkingSet64, initialHandles, finalHandles = process.HandleCount },
                    ui = new { queue = Latencies(run.QueueMs), requestToDraw = Latencies(run.DrawMs), run.Actions,
                        draws = verificationDraws - initialDraws, materializedRows = Entries.Items.Count, visibleContainers,
                        largeUnknownLabels = textBlocks.Select(t => new { t.Text, t.ActualWidth, t.ActualHeight, wrapping = t.TextWrapping.ToString(), alignment = t.HorizontalAlignment.ToString() }).ToArray(),
                        finalStatus, statusRemainsFinal = expectedState, Model.CanScan, Model.IsScanning },
                    cancellation = cancel, summary = analysis
                };
                reports.Add(report);
                await File.WriteAllTextAsync(Path.Combine(output, name + ".json"), JsonSerializer.Serialize(report, LiveJson));
                if (!expectedState) throw new InvalidOperationException("Unexpected completion state; see per-run report.");
                await Task.Delay(1000);
            }
            await File.WriteAllTextAsync(Path.Combine(output, "report.json"), JsonSerializer.Serialize(new { completed = reports.Count == 3, reports }, LiveJson));
            Title = "DiskScope · C: 일반 권한 검증 완료";
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(Path.Combine(output, "failure.txt"), ex.ToString());
            Model.Status = "드라이브 검증 실패 · " + ex.Message;
        }
    }

    private Task Dispatch(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(() => { try { action(); completed.SetResult(); } catch (Exception ex) { completed.SetException(ex); } }))
            completed.SetException(new InvalidOperationException("UI dispatcher closed."));
        return completed.Task;
    }
    private static IEnumerable<TextBlock> VisualText(DependencyObject root)
    {
        if (root is TextBlock text) yield return text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in VisualText(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static object Summarize(ScanSnapshot data)
    {
        var flags = Enum.GetValues<EntryState>().Where(s => s != EntryState.Complete).ToDictionary(s => s, _ => 0);
        var errors = new Dictionary<int, int>(); int directories = 0;
        long[] distribution = new long[6];
        foreach (var node in data.Nodes)
        {
            if (node.IsDirectory) directories++;
            else
            {
                long? size = node.Metadata.LogicalBytes;
                int bucket = size is null ? 5 : size == 0 ? 0 : size < 4096 ? 1 : size < 1048576 ? 2 : size < 1073741824 ? 3 : 4;
                distribution[bucket]++;
            }
            foreach (var state in flags.Keys) if (node.Metadata.State.HasFlag(state)) flags[state]++;
            if (node.Metadata.NativeError != 0) errors[node.Metadata.NativeError] = errors.GetValueOrDefault(node.Metadata.NativeError) + 1;
        }
        return new { entries = data.Nodes.Count, directories, data.Total, data.AliasCount, data.Cancelled, data.Started, data.Finished,
            issueFlags = flags.ToDictionary(x => x.Key.ToString(), x => x.Value), nativeErrors = errors,
            logicalFileSizeBuckets = new { empty = distribution[0], below4KiB = distribution[1], below1MiB = distribution[2], below1GiB = distribution[3], atLeast1GiB = distribution[4], unknown = distribution[5] },
            data.VolumesBefore, data.VolumesAfter };
    }
}
