using System.Diagnostics;
using System.Text.Json;
using DiskScope.Core;
using Microsoft.UI.Xaml;

namespace DiskScope.App;

// Compiled only with -p:EnableUiVerification=true, never in the delivered application.
public sealed partial class MainWindow
{
    private int verificationDraws, verificationResourceGeneration;

    private async Task RunUiVerification(string basicRoot, string largeRoot, string reportPath)
    {
        Title = "DiskScope · UI verification";
        var checks = new List<object>(); var queueDelays = new List<double>();
        using var probeCancel = new CancellationTokenSource();
        int failures = 0;
        void Check(string name, bool passed, object? evidence = null)
        { checks.Add(new { name, passed, evidence }); if (!passed) failures++; }
        async Task WaitFor(Func<bool> predicate)
        {
            for (int attempt = 0; attempt < 100 && !predicate(); attempt++) await Task.Delay(20);
        }
        var probe = Task.Run(async () =>
        {
            while (!probeCancel.IsCancellationRequested)
            {
                var requested = Stopwatch.GetTimestamp();
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!DispatcherQueue.TryEnqueue(() => { queueDelays.Add(Stopwatch.GetElapsedTime(requested).TotalMilliseconds); completed.TrySetResult(); })) break;
                await completed.Task;
                await Task.Delay(16);
            }
        });
        double cancelAck = -1, cleanup = -1;
        try
        {
            await Task.Delay(150);
            using (var fonts = new Microsoft.Graphics.Canvas.Text.CanvasFontSet(new Uri(labelFormat.FontFamily.Split('#')[0])))
                Check("bundled Pretendard resolves for XAML and Win2D", fonts.Fonts.Count > 0 &&
                    fonts.Fonts.Any(face => face.FamilyNames.Values.Any(name => name.Contains("Pretendard"))) &&
                    WelcomeTitle.FontFamily.Source.Contains("PretendardVariable.ttf") && PathBox.FontFamily.Source.Contains("PretendardVariable.ttf") &&
                    labelFormat.FontFamily.Contains("PretendardVariable.ttf"), new { faces = fonts.Fonts.Count, xamlFont = PathBox.FontFamily.Source, mapFont = labelFormat.FontFamily });
            Check("empty view / inactive result filters", WelcomePanel.Visibility == Visibility.Visible && !Model.HasResults && !Search.IsEnabled);
            await CaptureUi(Path.Combine(Path.GetDirectoryName(reportPath)!, "empty-dark.png"));
            PathBox.Text = basicRoot; await StartScan();
            Check("real scanner to bound UI", snapshot?.Total.LogicalBytes == 90226 && snapshot.Total.AllocatedBytes == 81920 && Entries.Items.Count == 3, new { Model.Logical, Model.Allocated, Model.Status });
            await WaitFor(() => verificationDraws > 0 && tiles.Length == 2);
            Check("actual Win2D draw / physical tiles", verificationDraws > 0 && tiles.Length == 2, new { verificationDraws, tileBytes = tiles.Sum(t => t.Item.Bytes) });
            int child = snapshot!.Children(folder).Single(i => snapshot.Nodes[i].Name == "A");
            await Navigate(child); Check("folder navigation", Entries.Items.Count == 1 && snapshot.Nodes[folder].Name == "A");
            Select(snapshot.Children(folder).Single());
            Check("selected file details", Model.Selection.Contains("원본.bin") && Model.Selection.Contains("16,384") && DetailsPanel.Visibility == Visibility.Visible);
            Check("Explorer reveal invocation returned", await RevealCurrent());
            await Up();
            suppressFilters = true; Search.Text = "하드링크"; suppressFilters = false;
            await RefreshQuery();
            Check("UI search / alias label", results.Length == 1 && ((EntryRow)Entries.Items[0]).Note.Contains("다른 이름에 귀속"));
            suppressFilters = true; Search.Text = ""; suppressFilters = false;

            PathBox.Text = largeRoot;
            var cancelTimer = DispatcherQueue.CreateTimer(); cancelTimer.Interval = TimeSpan.FromMilliseconds(30); cancelTimer.IsRepeating = false;
            long cancellationAt = 0;
            cancelTimer.Tick += (_, _) =>
            {
                var watch = Stopwatch.StartNew(); CancelScan(); cancelAck = watch.Elapsed.TotalMilliseconds;
                cancellationAt = Stopwatch.GetTimestamp();
            };
            cancelTimer.Start(); await StartScan(); cancelTimer.Stop();
            cleanup = cancellationAt == 0 ? -1 : Stopwatch.GetElapsedTime(cancellationAt).TotalMilliseconds;
            Check("UI cancellation acknowledgement", cancelAck >= 0 && cancelAck < 1000 && snapshot!.Cancelled, new { acknowledgementMs = cancelAck, workerAndPartialUiMs = cleanup });
            Check("new scan enabled after worker cleanup", Model.CanScan && !Model.IsScanning);

            snapshot = await Task.Run(TestSupport.SyntheticData.Million);
            folder = 0; selected = -1; expanded.Clear(); expanded.Add(0); page = treePage = 0;
            Model.Coverage = "합성 데이터 · 100만 파일"; Model.Logical = DisplaySize.Format(snapshot.Total.LogicalBytes); Model.Allocated = DisplaySize.Format(snapshot.Total.AllocatedBytes);
            await RefreshAll();
            suppressFilters = true; ScopeChoice.SelectedIndex = (int)QueryScope.LargestFiles; suppressFilters = false;
            await RefreshQuery(); await Task.Delay(100);
            int containers = Enumerable.Range(0, Entries.Items.Count).Count(i => Entries.ContainerFromIndex(i) is not null);
            Check("million-entry bounded native list", results.Length == 1000000 && Entries.Items.Count == 256 && containers > 0 && containers < 256,
                new { results = results.Length, materializedRows = Entries.Items.Count, realizedContainers = containers });
            Check("million-entry treemap grouping", tiles.Length <= 256 && tiles.Sum(t => t.Item.Bytes) == snapshot.Total.AllocatedBytes);
            page = 3906; ShowPage();
            Check("last page remains accessible", Entries.Items.Count == 64 && Model.Page.Contains("1,000,000"), Model.Page);
            suppressFilters = true; Search.Text = "file-0009"; Extension.Text = ".bin"; suppressFilters = false;
            page = 0; await Task.Delay(300); await RefreshQuery();
            await WaitFor(() => results.Length == 100000);
            Check("million-entry search", results.Length == 100000, new { count = results.Length, Search.Text, extension = Extension.Text });
            int generations = verificationResourceGeneration, draws = verificationDraws;
            Map.ForceSoftwareRenderer = true;
            await WaitFor(() => verificationResourceGeneration > generations && verificationDraws > draws);
            Check("Win2D device recreation with software renderer", verificationResourceGeneration > generations && verificationDraws > draws,
                new { verificationResourceGeneration, verificationDraws });
            Map.ForceSoftwareRenderer = false;
            Map.Invalidate(); await Task.Delay(50);
            AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1200, 850)); await Task.Delay(100);
            Check("dark layout / resize redraw", verificationDraws > draws);
            suppressFilters = true; Search.Text = Extension.Text = ""; ScopeChoice.SelectedIndex = 0; suppressFilters = false;
            PathBox.Text = basicRoot; await StartScan(); await Task.Delay(50);
            Check("small rescan replaces large index safely", snapshot!.Total.FileCount == 3 && Entries.Items.Count == 3 && tiles.Sum(t => t.Item.Bytes) == 81920);
            Check("result view replaces welcome", Model.HasResults && ResultsPane.Visibility == Visibility.Visible && WelcomePanel.Visibility == Visibility.Collapsed && Search.IsEnabled);
            await Task.Delay(120);
            Check("dark-only application and content", Application.Current.RequestedTheme == ApplicationTheme.Dark && Root.ActualTheme == ElementTheme.Dark);
            Check("native dark caption request accepted", captionAppearanceResult == 0, new { hresult = captionAppearanceResult });
            await CaptureUi(Path.Combine(Path.GetDirectoryName(reportPath)!, "results-dark.png"));
            AppWindow.Resize(new global::Windows.Graphics.SizeInt32(840, 850)); await Task.Delay(120);
            Check("compact layout retains list and scan actions", TreePane.Visibility == Visibility.Collapsed && MapPane.Visibility == Visibility.Collapsed && Entries.ActualWidth > 400 && ScanButton.ActualWidth >= 70);
            await CaptureUi(Path.Combine(Path.GetDirectoryName(reportPath)!, "results-compact.png"));
            AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1280, 900));
            await Task.Delay(100);
        }
        catch (Exception ex) { Check("unhandled UI verification error", false, ex.ToString()); }
        finally { probeCancel.Cancel(); await probe; }
        double[] sorted = queueDelays.Order().ToArray();
        double p95 = sorted.Length == 0 ? -1 : sorted[(int)Math.Floor((sorted.Length - 1) * 0.95)];
        Check("UI dispatcher delay p95 <= 100 ms", p95 >= 0 && p95 <= 100, new { samples = sorted.Length, p95Ms = p95, maximumMs = sorted.LastOrDefault() });
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllText(reportPath, JsonSerializer.Serialize(new
        {
            date = DateTimeOffset.Now, os = Environment.OSVersion.VersionString,
            framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            note = "Release x64 instrumented build; in-process UI actions, not injected mouse/keyboard latency. Dispatcher probe includes scanner, million-entry snapshot/query, draws and device recreation by software/hardware renderer switch. Actual device loss, native input/DPI/screen-reader acceptance is separate.",
            failures, checks, peakWorkingSet = Process.GetCurrentProcess().PeakWorkingSet64
        }, new JsonSerializerOptions { WriteIndented = true }));
        Model.Status = $"UI verification {(failures == 0 ? "PASS" : "FAIL")} · {reportPath}";
    }

    // Product-owned XAML render capture for layout review. Native window capture and
    // injected input timing remain separate checks; this does not capture OS chrome.
    private async Task CaptureUi(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(Root);
        var pixels = await bitmap.GetPixelsAsync();
        byte[] bytes = new byte[pixels.Length];
        using (var reader = global::Windows.Storage.Streams.DataReader.FromBuffer(pixels)) reader.ReadBytes(bytes);
        var directory = await global::Windows.Storage.StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var file = await directory.CreateFileAsync(Path.GetFileName(path), global::Windows.Storage.CreationCollisionOption.ReplaceExisting);
        using var stream = await file.OpenAsync(global::Windows.Storage.FileAccessMode.ReadWrite);
        var encoder = await global::Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(global::Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
        await encoder.FlushAsync();
    }
}
