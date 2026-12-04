using System.Diagnostics;
using DiskScope.Core;
using DiskScope.Windows;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Win = global::Windows;

namespace DiskScope.App;

public sealed partial class MainWindow : Window
{
    public ExplorerViewModel Model { get; } = new();
    private ScanSnapshot? snapshot;
    private CancellationTokenSource? scanCancel, queryCancel;
    private readonly object progressGate = new();
    private ScanProgress? latestProgress;
    private readonly DispatcherQueueTimer progressTimer, searchTimer;
    private readonly HashSet<int> expanded = [];
    private (int Id, int Depth)[] tree = [];
    private int[] results = [];
    private TileWeight[] weights = [];
    private MapTile[] tiles = [];
    private int folder, selected = -1, page, treePage, queryVersion, mapVersion, treeVersion;
    private bool ready, closed, suppressFilters;
    private int captionAppearanceResult, hoveredTile = -1;
    private long scanGoal;
    private readonly AppSettings settings = AppSettings.Load();
    private const int PageSize = 256, TreePageSize = 128;
    // Below this content height the page scrolls instead of squeezing the result list.
    private const double MinimumMainHeight = 560, ShortWindowHeight = 820;
    private const string DefaultMapHint = "클릭해서 선택 · 더블클릭으로 폴더 열기 · 우클릭 메뉴";
    private readonly CanvasTextFormat labelFormat = new()
    {
        // Win2D requires a file URI for custom fonts in unpackaged applications.
        FontFamily = new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "PretendardVariable.ttf")).AbsoluteUri + "#Pretendard Variable",
        FontSize = 12
    };
    private readonly Win.UI.Color[] colors = [
        Win.UI.Color.FromArgb(255, 61, 78, 107), Win.UI.Color.FromArgb(255, 73, 76, 108),
        Win.UI.Color.FromArgb(255, 93, 86, 80), Win.UI.Color.FromArgb(255, 90, 72, 87),
        Win.UI.Color.FromArgb(255, 69, 88, 102), Win.UI.Color.FromArgb(255, 81, 85, 92)];

    public MainWindow()
    {
        InitializeComponent();
        SizeToDisplay();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DiskScope.ico"));
        captionAppearanceResult = WindowAppearance.ApplyDarkCaption(WinRT.Interop.WindowNative.GetWindowHandle(this));
        progressTimer = DispatcherQueue.CreateTimer(); progressTimer.Interval = TimeSpan.FromMilliseconds(150);
        progressTimer.Tick += (_, _) => ShowProgress();
        searchTimer = DispatcherQueue.CreateTimer(); searchTimer.Interval = TimeSpan.FromMilliseconds(250); searchTimer.IsRepeating = false;
        searchTimer.Tick += async (_, _) => { page = 0; await RefreshQuery(); };
        Activated += (_, _) =>
        {
            if (ready && !closed)
            {
                captionAppearanceResult = WindowAppearance.ApplyDarkCaption(WinRT.Interop.WindowNative.GetWindowHandle(this));
                Map.Invalidate();
            }
        };
        Root.ActualThemeChanged += (_, _) => Map.Invalidate();
        Closed += (_, _) =>
        {
            closed = true; scanCancel?.Cancel(); queryCancel?.Cancel();
            progressTimer.Stop(); searchTimer.Stop();
            Map.RemoveFromVisualTree(); labelFormat.Dispose();
        };
        ready = true;
        Root.Loaded += OnLoaded;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);

    private void SizeToDisplay()
    {
        // AppWindow works in physical pixels while the layout is designed in DIPs: a fixed
        // 1420x940 was only 947x627 DIPs at 150 % scaling and left no room for the results.
        double scale = Math.Max(1, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = (int)Math.Min(1440 * scale, area.Width * 0.94), height = (int)Math.Min(940 * scale, area.Height * 0.94);
        AppWindow.MoveAndResize(new Win.Graphics.RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(640 * scale);
            presenter.PreferredMinimumHeight = (int)(480 * scale);
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= OnLoaded;
        try
        {
            var volumes = await Task.Run(VolumeCatalog.LocalDrives);
            if (closed) return;
            Drives.ItemsSource = volumes.Select(v => v.Root).ToArray();
            DriveCards.ItemsSource = volumes.Select(v => new DriveCard(v)).ToArray();
            Model.Volume = string.Join("   ·   ", volumes.Select(v => $"{v.Root} {v.FileSystem}  여유 {(v.Free is { } f ? DisplaySize.Format(f) : "미확인")}"));
            string[] args = Environment.GetCommandLineArgs();
            int pathArg = Array.IndexOf(args, "--path");
            if (pathArg >= 0 && pathArg + 1 < args.Length) PathBox.Text = args[pathArg + 1];
            else if (settings.LastPath is { Length: > 0 } last && PathBox.Text.Length == 0) PathBox.Text = last;
#if DISKSCOPE_UI_VERIFY
            int explorerArg = Array.IndexOf(args, "--explorer-verify");
            if (explorerArg >= 0 && explorerArg + 1 < args.Length)
                await RunExplorerVerification(args[explorerArg + 1]);
            int verifyArg = Array.IndexOf(args, "--ui-verify");
            if (verifyArg >= 0 && verifyArg + 3 < args.Length)
                await RunUiVerification(args[verifyArg + 1], args[verifyArg + 2], args[verifyArg + 3]);
            int liveArg = Array.IndexOf(args, "--live-drive-verify");
            if (liveArg >= 0 && liveArg + 2 < args.Length)
                await RunLiveDriveVerification(args[liveArg + 1], args[liveArg + 2]);
#endif
        }
        catch (Exception ex) { Model.Status = "드라이브 목록을 읽지 못했습니다. " + ex.Message; }
    }

    private void OnDriveSelected(object sender, SelectionChangedEventArgs e)
    { if (ready && Drives.SelectedItem is string drive) PathBox.Text = drive; }
    private async void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Win.Storage.Pickers.FolderPicker(); picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var chosen = await picker.PickSingleFolderAsync();
            if (chosen is not null) PathBox.Text = chosen.Path;
        }
        catch (Exception ex) { Model.Status = "폴더 선택 실패: " + ex.Message; }
    }
    private async void OnStartScan(object sender, RoutedEventArgs e) => await StartScan();
    private async void OnDriveCardClick(object sender, RoutedEventArgs e)
    { if (sender is Button { Tag: string root } && !Model.IsScanning) { PathBox.Text = root; await StartScan(); } }
    private async void OnPathKeyDown(object sender, KeyRoutedEventArgs e)
    { if (e.Key == Win.System.VirtualKey.Enter) { e.Handled = true; await StartScan(); } }
    private async Task StartScan()
    {
        if (Model.IsScanning) return;
        try
        {
            string path = PathPolicy.Normalize(PathBox.Text);
            settings.LastPath = path; settings.Save();
            // Whole-drive scans have a fair goal (the drive's used space) for a determinate bar.
            scanGoal = string.Equals(Path.GetPathRoot(path), path, StringComparison.OrdinalIgnoreCase)
                ? await Task.Run(() => VolumeCatalog.Read(path).Used ?? 0) : 0;
            Model.ProgressIndeterminate = scanGoal <= 0; Model.ProgressValue = 0;
            scanCancel = new(); queryCancel?.Cancel();
            Model.IsScanning = true; Model.CanScan = false; Model.Status = "스캔 준비 중…";
            Model.Coverage = "스캔 중";
            Model.Summary = snapshot is null ? "일반 권한 · 메타데이터만 읽는 중" : "이전 결과 표시 중 · 새 스캔 진행 중";
            if (snapshot is null)
            {
                DriveCards.Visibility = Visibility.Collapsed;
                WelcomeTitle.Text = "공간을 살펴보는 중";
                WelcomeDescription.Text = "확인한 파일과 폴더를 모으고 있습니다.\n취소하면 지금까지의 결과를 볼 수 있어요.";
            }
            lock (progressGate) latestProgress = null;
            progressTimer.Start(); var watch = Stopwatch.StartNew();
            var progress = new LatestProgress(value => { lock (progressGate) latestProgress = value; });
            var scanTask = new DirectoryScanner().ScanAsync([path], progress, scanCancel.Token);
#if DISKSCOPE_UI_VERIFY
            ObserveVerificationScan(scanTask);
#endif
            var result = await scanTask;
            // Stop and discard progress before awaiting result rendering. A queued tick must
            // not replace the final status with the last traversal notification.
            progressTimer.Stop();
            lock (progressGate) latestProgress = null;
            if (closed) return;
            // No old row/tile ID may be interpreted against the newly published index.
            queryCancel?.Cancel(); queryVersion++; treeVersion++; mapVersion++;
            results = []; tree = []; weights = []; tiles = [];
            Entries.ItemsSource = null; Folders.ItemsSource = null;
            snapshot = result; folder = result.Roots[0]; selected = -1; page = treePage = 0;
            DetailsPanel.Visibility = Visibility.Collapsed;
            Map.Invalidate();
            expanded.Clear(); expanded.Add(folder);
            Model.Logical = DisplaySize.Known(result.Total.LogicalBytes, result.Total.UnknownLogical);
            Model.Allocated = DisplaySize.Known(result.Total.AllocatedBytes, result.Total.UnknownAllocation);
            Model.Coverage = result.Cancelled ? "취소 · 부분 결과" : result.Total.IssueCount > 0 ? "일부 미확인" : "선택 범위 완료";
            Model.Summary = $"파일 {result.Total.FileCount:N0}개 · 미확인·제외 {result.Total.IssueCount:N0}개 · 별칭 {result.AliasCount:N0}개";
            Model.ScanAction = "다시 스캔";
            Model.SnapshotNotice = $"{result.Finished:MM/dd HH:mm:ss}까지 수집한 결과 · 외부 삭제·이동·용량 변경은 다시 스캔하면 반영됩니다.";
            Model.Status = $"{(result.Cancelled ? "취소 후 작업 종료" : "스캔 완료")} · {watch.Elapsed.TotalSeconds:N2}초 · " +
                $"항목 {result.Nodes.Count:N0}개 (초당 {result.Nodes.Count / Math.Max(0.001, watch.Elapsed.TotalSeconds):N0}개) · {result.Started:HH:mm:ss}–{result.Finished:HH:mm:ss}";
            Model.Selection = "목록 또는 타일을 선택하세요. Enter·더블클릭으로 폴더를 열고 Alt+↑로 올라갑니다.";
            ShowVolume(result);
            await RefreshAll();
        }
        catch (Exception ex) { if (!closed) { Model.Status = "스캔 실패: " + ex.Message; Model.Coverage = "실패"; } }
        finally
        {
            progressTimer.Stop(); scanCancel?.Dispose(); scanCancel = null;
            if (!closed)
            {
                Model.IsScanning = false; Model.CanScan = true;
                Model.ProgressIndeterminate = false; Model.ProgressValue = 0; scanGoal = 0;
                if (snapshot is null)
                {
                    DriveCards.Visibility = Visibility.Visible;
                    WelcomeTitle.Text = "저장 공간을 한눈에";
                    WelcomeDescription.Text = "위에서 드라이브나 폴더를 선택하고\n스캔을 시작해 보세요.";
                }
            }
        }
    }
    private void ShowProgress()
    {
        if (scanCancel?.IsCancellationRequested == true) return;
        ScanProgress? value; lock (progressGate) value = latestProgress;
        if (value is not { } p) return;
        double seconds = Math.Max(0.001, p.Elapsed.TotalSeconds);
        string percent = "";
        if (scanGoal > 0)
        {
            // Allocation seen so far against the drive's used space; never shown as done early.
            double ratio = Math.Clamp((double)p.AllocatedEstimate / scanGoal, 0, 0.99);
            Model.ProgressValue = ratio * 100; percent = $"약 {ratio * 100:N0}% · ";
        }
        Model.Status = $"스캔 중 · {percent}항목 {p.Entries:N0}개 · 폴더 {p.Directories:N0}개 · {DisplaySize.Format(p.AllocatedEstimate)} · " +
            $"초당 {p.Entries / seconds:N0}개 · {seconds:N1}초 · {p.CurrentPath}";
    }
    private void OnCancelScan(object sender, RoutedEventArgs e) => CancelScan();
    private void CancelScan()
    {
        if (!Model.IsScanning) return;
        Model.Status = "취소 요청됨 · 진행 중인 메타데이터 작업이 끝나면 부분 결과를 표시합니다.";
        scanCancel?.Cancel();
    }
    private void ShowVolume(ScanSnapshot result)
    {
        var volume = result.VolumesAfter.FirstOrDefault();
        if (volume?.Used is not { } used || volume.Capacity is not { } capacity) { Model.Volume = "드라이브 용량 미확인"; return; }
        long difference = checked(used - result.Total.AllocatedBytes);
        bool changed = result.VolumesBefore.FirstOrDefault()?.Free != volume.Free;
        Model.Volume = $"{volume.Root} {volume.FileSystem} · 전체 {DisplaySize.Format(capacity)} · 사용 {DisplaySize.Format(used)} · 여유 {DisplaySize.Format(volume.Free!.Value)}" +
            $" · 스캔 밖·미확인 차이 {DisplaySize.Format(difference)}{(difference < 0 ? " (불일치)" : "")}{(changed ? " · 스캔 중 볼륨 사용량 변경" : "")}";
    }

    private SizeMetric Metric => MetricChoice.SelectedIndex == 1 ? SizeMetric.Logical : SizeMetric.Allocated;
    private async Task RefreshAll()
    {
        if (snapshot is null || closed) return;
        Model.HasResults = true;
        WelcomePanel.Visibility = TreeWelcome.Visibility = Visibility.Collapsed;
        ResultsPane.Visibility = FilterBar.Visibility = PagerBar.Visibility = Visibility.Visible;
        Model.CurrentPath = snapshot.PathOf(folder);
        UpdateCrumbs();
        await RefreshQuery(); await RefreshTree(); await RefreshWeights();
    }
    private void UpdateCrumbs()
    {
        if (snapshot is null) return;
        var chain = new List<Crumb>();
        for (int id = folder; id >= 0; id = snapshot.Nodes[id].Parent) chain.Add(new(id, snapshot.Nodes[id].Name));
        chain.Reverse();
        Crumbs.ItemsSource = chain;
        Crumbs.Visibility = Visibility.Visible; PathPlaceholder.Visibility = Visibility.Collapsed;
    }
    private async void OnCrumbClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    { if (args.Item is Crumb crumb && crumb.Id != folder) await Navigate(crumb.Id); }
    private async Task RefreshQuery()
    {
        if (snapshot is null || closed) return;
        searchTimer.Stop();
        queryCancel?.Cancel(); queryCancel?.Dispose(); queryCancel = new(); var token = queryCancel.Token;
        int version = ++queryVersion; var data = snapshot; int current = folder;
        var scope = (QueryScope)Math.Max(0, ScopeChoice.SelectedIndex); var metric = Metric;
        string search = Search.Text, extension = Extension.Text;
        try
        {
            int[] found = await Task.Run(() => SnapshotQuery.Find(data, current, scope, search, extension, metric, token), token);
            if (closed || version != queryVersion) return;
            results = found; ShowPage();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Model.Status = "목록 처리 실패: " + ex.Message; }
    }
    private void ShowPage()
    {
        if (snapshot is null) return;
        page = Math.Clamp(page, 0, Math.Max(0, (results.Length - 1) / PageSize));
        // Native ListView virtualizes containers; materialized row models are additionally bounded.
        var totals = snapshot.Totals(folder); var metric = Metric;
        long baseBytes = metric == SizeMetric.Logical ? totals.LogicalBytes : totals.AllocatedBytes;
        var rows = results.Skip(page * PageSize).Take(PageSize).Select(id => new EntryRow(snapshot, id, baseBytes, metric)).ToArray();
        Entries.ItemsSource = rows;
        Entries.SelectedItem = rows.FirstOrDefault(r => r.Id == selected);
        Model.Page = results.Length == 0 ? "일치하는 항목이 없습니다." : $"{results.Length:N0}개 · {page * PageSize + 1:N0}–{page * PageSize + rows.Length:N0} · {page + 1:N0}/{(results.Length + PageSize - 1) / PageSize:N0} 페이지";
    }
    private async Task RefreshTree()
    {
        if (snapshot is null || closed) return;
        var data = snapshot; var open = expanded.ToHashSet(); int version = ++treeVersion;
        var next = await Task.Run(() =>
        {
            var list = new List<(int, int)>(); var stack = new Stack<(int Id, int Depth)>();
            foreach (int root in data.Roots.Reverse()) stack.Push((root, 0));
            while (stack.TryPop(out var row))
            {
                list.Add(row);
                if (!open.Contains(row.Id)) continue;
                int[] children = data.Children(row.Id).Where(i => data.Nodes[i].IsDirectory)
                    .OrderByDescending(i => data.Nodes[i].Name, StringComparer.Ordinal).ToArray();
                foreach (int child in children) stack.Push((child, row.Depth + 1));
            }
            return list.ToArray();
        });
        if (!closed && ReferenceEquals(data, snapshot) && version == treeVersion) { tree = next; ShowTreePage(); }
    }
    private void ShowTreePage()
    {
        if (snapshot is null) return;
        treePage = Math.Clamp(treePage, 0, Math.Max(0, (tree.Length - 1) / TreePageSize));
        var rows = tree.Skip(treePage * TreePageSize).Take(TreePageSize)
            .Select(x => new FolderRow(x.Id, snapshot.Nodes[x.Id].Parent < 0 ?
                Path.GetFileName(Path.TrimEndingDirectorySeparator(snapshot.Nodes[x.Id].Name)) is { Length: > 0 } rootName ? rootName : snapshot.Nodes[x.Id].Name
                : snapshot.Nodes[x.Id].Name, x.Depth, expanded.Contains(x.Id))).ToArray();
        Folders.ItemsSource = rows; Folders.SelectedItem = rows.FirstOrDefault(r => r.Id == folder);
        int pages = Math.Max(1, (tree.Length + TreePageSize - 1) / TreePageSize);
        TreePage.Text = $"{treePage + 1}/{pages}";
        // A single page needs no pager; it only takes room in the sidebar.
        TreePager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
    }
    private async Task Navigate(int id)
    {
        if (snapshot is null || id < 0 || id >= snapshot.Nodes.Count || !snapshot.Nodes[id].IsDirectory) return;
        folder = id; selected = -1; page = 0; expanded.Add(id);
        DetailsPanel.Visibility = Visibility.Collapsed;
        results = []; weights = []; tiles = []; hoveredTile = -1; mapVersion++; Entries.ItemsSource = null; Map.Invalidate();
        Model.MapHint = DefaultMapHint;
        Model.Selection = "목록이나 타일에서 항목을 선택하세요.";
        suppressFilters = true; ScopeChoice.SelectedIndex = 0; Search.Text = Extension.Text = ""; suppressFilters = false;
        await RefreshAll();
    }
    private async void OnFolderClick(object sender, ItemClickEventArgs e) { if (e.ClickedItem is FolderRow row) await Navigate(row.Id); }
    private async void OnToggleFolder(object sender, RoutedEventArgs e)
    { if (sender is Button { Tag: int id }) { if (!expanded.Add(id)) expanded.Remove(id); await RefreshTree(); } }
    private async void OnUp(object sender, RoutedEventArgs e) => await Up();
    private async Task Up() { if (snapshot is not null && snapshot.Nodes[folder].Parent >= 0) await Navigate(snapshot.Nodes[folder].Parent); }
    private void OnPreviousTreePage(object sender, RoutedEventArgs e) { treePage--; ShowTreePage(); }
    private void OnNextTreePage(object sender, RoutedEventArgs e) { treePage++; ShowTreePage(); }
    private void OnPreviousPage(object sender, RoutedEventArgs e) { page--; ShowPage(); }
    private void OnNextPage(object sender, RoutedEventArgs e) { page++; ShowPage(); }
    private async void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    { if (!ready || suppressFilters) return; page = 0; await RefreshQuery(); if (ReferenceEquals(sender, MetricChoice)) await RefreshWeights(); }
    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    { if (ready && !suppressFilters) { queryCancel?.Cancel(); searchTimer.Stop(); searchTimer.Start(); } }

    private void OnEntrySelection(object sender, SelectionChangedEventArgs e)
    { if (Entries.SelectedItem is EntryRow row) Select(row.Id); }
    private void Select(int id)
    {
        if (snapshot is null || id < 0 || id >= snapshot.Nodes.Count) return;
        selected = id; var n = snapshot.Nodes[id]; var totals = snapshot.Totals(id); int owner = snapshot.AllocationOwner(id);
        DetailsPanel.Visibility = Visibility.Visible;
        string ownership = owner >= 0 && owner != id ? "\n공간 귀속: " + snapshot.PathOf(owner) : "";
        Model.Selection = $"{snapshot.PathOf(id)}\n논리 {totals.LogicalBytes:N0} B · 고유 할당 {totals.AllocatedBytes:N0} B" +
            $" · 미확인 논리 {totals.UnknownLogical:N0}개 / 할당 {totals.UnknownAllocation:N0}개\n{DisplaySize.State(n.Metadata.State)}" +
            $" · 링크 {n.Metadata.LinkCount}개 · 데이터 스트림 {n.Metadata.StreamCount}개" +
            (n.Metadata.NativeError != 0 ? $" · Windows 오류 {n.Metadata.NativeError}" : "") + ownership;
        Map.Invalidate();
    }
    private async void OnEntryDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    { if (Entries.SelectedItem is EntryRow row) await Navigate(row.Id); }
    private async void OnEntryKeyDown(object sender, KeyRoutedEventArgs e)
    { if (e.Key == Win.System.VirtualKey.Enter && Entries.SelectedItem is EntryRow row) { e.Handled = true; await Navigate(row.Id); } }
    private async void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Win.System.VirtualKey.Escape) CancelScan();
        bool control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Win.System.VirtualKey.Control).HasFlag(Win.UI.Core.CoreVirtualKeyStates.Down);
        if (control && e.Key == Win.System.VirtualKey.F && Model.HasResults) { e.Handled = true; Search.Focus(FocusState.Keyboard); Search.SelectAll(); return; }
        if (control && e.Key == Win.System.VirtualKey.L) { e.Handled = true; PathBox.Focus(FocusState.Keyboard); PathBox.SelectAll(); return; }
        if (e.Key == Win.System.VirtualKey.Back && e.OriginalSource is not TextBox && Model.HasResults) { e.Handled = true; await Up(); return; }
        if (e.Key == Win.System.VirtualKey.F5) { e.Handled = true; await StartScan(); }
        if (e.Key == Win.System.VirtualKey.Up && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Win.System.VirtualKey.Menu).HasFlag(Win.UI.Core.CoreVirtualKeyStates.Down))
        { e.Handled = true; await Up(); }
    }
    private async Task RefreshWeights()
    {
        if (snapshot is null || closed) return;
        var data = snapshot; int current = folder; var metric = Metric;
        var next = await Task.Run(() => TreemapLayout.Weights(data, current, metric));
        if (closed || snapshot != data || folder != current || Metric != metric) return;
        weights = next; await LayoutMap();
    }
    private async Task LayoutMap()
    {
        if (!ready || closed || Map.ActualWidth <= 0 || Map.ActualHeight <= 0) return;
        int version = ++mapVersion; var data = weights; double width = Map.ActualWidth, height = Map.ActualHeight;
        var next = await Task.Run(() => TreemapLayout.Create(data, width, height));
        if (closed || version != mapVersion) return;
        tiles = next; hoveredTile = -1; Model.MapHint = DefaultMapHint; Map.Invalidate();
    }
    private async void OnMapSizeChanged(object sender, SizeChangedEventArgs e) => await LayoutMap();
    private void OnMainScrollSizeChanged(object sender, SizeChangedEventArgs e) => FitMainPane();
    private void FitMainPane()
    {
        // Fill the window; when it is shorter than the minimum, scroll the page instead.
        if (MainScroll.ActualHeight > 0) MainPane.Height = Math.Max(MainScroll.ActualHeight, MinimumMainHeight);
    }
    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!ready) return;
        double width = e.NewSize.Width, height = e.NewSize.Height;
        // Short windows (laptops at 125-150 %) drop the page heading, notices and footer and
        // shrink the totals, so the list and map keep their room.
        bool shortWindow = height < ShortWindowHeight;
        HeaderPanel.Visibility = FooterNote.Visibility = SnapshotNoticeText.Visibility = WelcomeIcon.Visibility =
            WelcomeDescription.Visibility = WelcomeNote.Visibility = shortWindow ? Visibility.Collapsed : Visibility.Visible;
        StatsCard.Padding = shortWindow ? new Thickness(18, 10, 18, 10) : new Thickness(20, 14, 20, 14);
        LogicalText.FontSize = AllocatedText.FontSize = shortWindow ? 22 : 28;
        CoverageText.FontSize = shortWindow ? 18 : 22;
        MainPane.RowSpacing = shortWindow ? 8 : 12;
        TreePane.Visibility = width >= 1080 ? Visibility.Visible : Visibility.Collapsed;
        TreeColumn.Width = new GridLength(width >= 1080 ? 228 : 0);
        MapPane.Visibility = width >= 900 ? Visibility.Visible : Visibility.Collapsed;
        MapColumn.Width = width >= 900 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ResultsPane.ColumnSpacing = width >= 900 ? 18 : 0;
        MainPane.Padding = new Thickness(width >= 1200 ? 28 : 18, shortWindow ? 14 : 22, width >= 1200 ? 28 : 18, shortWindow ? 10 : 16);
        bool compact = width < 800;
        CoverageColumn.Width = compact ? new GridLength(0) : new GridLength(1.15, GridUnitType.Star);
        Grid.SetRow(CoveragePanel, compact ? 1 : 0);
        Grid.SetColumn(CoveragePanel, compact ? 0 : 2);
        Grid.SetColumnSpan(CoveragePanel, compact ? 2 : 1);
        DriveColumn.Width = new GridLength(compact ? 100 : 116);
        ScopeColumn.Width = new GridLength(compact ? 114 : 126);
        ExtensionColumn.Width = new GridLength(compact ? 74 : 98);
        MetricColumn.Width = new GridLength(compact ? 138 : 146);
        FitMainPane();
    }
    private void OnCreateResources(CanvasControl sender, CanvasCreateResourcesEventArgs args)
    {
#if DISKSCOPE_UI_VERIFY
        verificationResourceGeneration++;
#endif
        // CanvasControl recreates its device on device loss. No cached GPU resources survive a draw.
        if (ready && !closed) sender.Invalidate();
    }
    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
#if DISKSCOPE_UI_VERIFY
        verificationDraws++;
        RecordVerificationDraw();
#endif
        var ds = args.DrawingSession;
        bool highContrast = DesktopAppearance.IsHighContrast();
        static Win.UI.Color FromColorRef(uint value) => Win.UI.Color.FromArgb(255, (byte)(value & 255), (byte)((value >> 8) & 255), (byte)((value >> 16) & 255));
        var background = FromColorRef(DesktopAppearance.SystemColor(false));
        var foreground = highContrast ? FromColorRef(DesktopAppearance.SystemColor(true)) :
            Win.UI.Color.FromArgb(255, 241, 242, 244);
        var accent = Win.UI.Color.FromArgb(255, 225, 226, 230);
        if (tiles.Length == 0)
        {
            ds.DrawText(snapshot is null ? "폴더를 스캔하면\n공간 분포를 볼 수 있습니다." : "표시할 확인된 크기가 없습니다.\n논리 크기 기준이나 목록을 확인하세요.",
                new Win.Foundation.Rect(18, 24, Math.Max(1, sender.ActualWidth - 36), Math.Max(1, sender.ActualHeight - 48)), foreground, labelFormat);
            return;
        }
        var hover = Win.UI.Color.FromArgb(255, 150, 153, 162);
        for (int index = 0; index < tiles.Length; index++)
        {
            var tile = tiles[index];
            var bounds = new Win.Foundation.Rect(tile.X + 2, tile.Y + 2, Math.Max(0, tile.Width - 4), Math.Max(0, tile.Height - 4));
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            int colorIndex = tile.Item.NodeId < 0 ? 0 : tile.Item.NodeId % colors.Length;
            float radius = Math.Min(7, (float)Math.Min(bounds.Width, bounds.Height) / 4);
            ds.FillRoundedRectangle(bounds, radius, radius, highContrast ? background : colors[colorIndex]);
            if (highContrast || tile.Item.NodeId == selected)
                ds.DrawRoundedRectangle(bounds, radius, radius, highContrast ? foreground : accent, tile.Item.NodeId == selected ? 2.5f : 1);
            else if (index == hoveredTile)
                ds.DrawRoundedRectangle(bounds, radius, radius, hover, 1.5f);
            if (tile.Width < 70 || tile.Height < 42) continue;
            string name = tile.Item.NodeId < 0 ? $"기타 {tile.Item.GroupCount:N0}개" :
                tile.Item.OwnStreams ? "폴더 자체 스트림" : snapshot?.Nodes[tile.Item.NodeId].Name ?? "";
            var textBounds = new Win.Foundation.Rect(bounds.X + 8, bounds.Y + 6, Math.Max(1, bounds.Width - 16), Math.Max(1, bounds.Height - 12));
            using var clip = ds.CreateLayer(1, textBounds);
            ds.DrawText(name + "\n" + DisplaySize.Format(tile.Item.Bytes), textBounds, foreground, labelFormat);
        }
    }
    private async void OnMapPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(Map).Properties.IsRightButtonPressed) return;
        var p = e.GetCurrentPoint(Map).Position;
        var hit = tiles.Where(t => t.Contains(p.X, p.Y)).Select(t => (MapTile?)t).FirstOrDefault();
        if (hit is not { } tile) return;
        if (tile.Item.NodeId < 0)
        {
            DetailsPanel.Visibility = Visibility.Visible;
            Model.Selection = $"작은 항목 {tile.Item.GroupCount:N0}개 · {DisplaySize.Format(tile.Item.Bytes)}. 목록의 검색·페이지 이동으로 개별 항목을 확인하세요.";
            return;
        }
        int id = tile.Item.NodeId; Select(id);
        suppressFilters = true; ScopeChoice.SelectedIndex = 0; Search.Text = Extension.Text = ""; suppressFilters = false;
        await RefreshQuery();
        int index = Array.IndexOf(results, id);
        if (index >= 0) { page = index / PageSize; ShowPage(); Entries.ScrollIntoView(Entries.SelectedItem); }
    }
    private void OnMapPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Map).Position;
        int index = Array.FindIndex(tiles, t => t.Contains(point.X, point.Y));
        if (index == hoveredTile) return;
        hoveredTile = index; Map.Invalidate();
        if (index < 0 || snapshot is null) { Model.MapHint = DefaultMapHint; return; }
        var item = tiles[index].Item; long total = tiles.Sum(t => t.Item.Bytes);
        string name = item.NodeId < 0 ? $"작은 항목 {item.GroupCount:N0}개" : item.OwnStreams ? "폴더 자체 스트림" : snapshot.Nodes[item.NodeId].Name;
        Model.MapHint = $"{name} · {DisplaySize.Format(item.Bytes)} · {(total > 0 ? (double)item.Bytes / total : 0):P1}";
    }
    private void OnMapPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (hoveredTile < 0) return;
        hoveredTile = -1; Model.MapHint = DefaultMapHint; Map.Invalidate();
    }
    private async void OnMapDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    { if (selected >= 0) await Navigate(selected); }
    private sealed class LatestProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
    { public void Report(ScanProgress value) => report(value); }
}
