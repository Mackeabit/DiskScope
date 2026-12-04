using DiskScope.Core;
using DiskScope.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace DiskScope.App;

public sealed partial class MainWindow
{
    private bool openingExplorer;
    private sealed record ExplorerAction(string Path, bool OpenFolder);

    private async void OnReveal(object sender, RoutedEventArgs e) => await RevealCurrent();

    private Task<bool> RevealCurrent()
    {
        if (snapshot is null) return Task.FromResult(false);
        int id = selected >= 0 ? selected : folder;
        // No selection means opening the folder currently being browsed; a selected file
        // is highlighted in its parent. A selected folder opens its contents.
        return ExecuteExplorerAction(new(snapshot.PathOf(id), snapshot.Nodes[id].IsDirectory));
    }

    private async Task<bool> ExecuteExplorerAction(ExplorerAction action)
    {
        if (openingExplorer || closed) return false;
        openingExplorer = true;
        try
        {
            await ExplorerLauncher.OpenAsync(action.Path, action.OpenFolder);
            if (!closed) Model.Status = (action.OpenFolder ? "탐색기에서 폴더 열기: " : "탐색기에서 항목 선택: ") + action.Path;
            return true;
        }
        catch (Exception ex)
        {
            if (!closed)
                Model.Status = ex is FileNotFoundException or DirectoryNotFoundException ||
                    ex.HResult is unchecked((int)0x80070002) or unchecked((int)0x80070003)
                    ? "현재 경로가 없습니다. 스캔 이후 삭제·이동되었을 수 있습니다. 다시 스캔해 주세요. · " + action.Path
                    : "탐색기 열기 실패: " + ex.Message + " · " + action.Path;
            return false;
        }
        finally { openingExplorer = false; }
    }

    private MenuFlyout CreateExplorerMenu(ScanSnapshot data, int id)
    {
        var menu = new MenuFlyout();
        string path = data.PathOf(id);
        void Add(string label, bool openFolder)
        {
            // Capture the clicked path, so a later selection or rescan cannot retarget it.
            var item = new MenuFlyoutItem { Text = label, Tag = new ExplorerAction(path, openFolder) };
            item.Click += async (_, _) => await ExecuteExplorerAction((ExplorerAction)item.Tag);
            menu.Items.Add(item);
        }
        if (data.Nodes[id].IsDirectory) Add("탐색기에서 폴더 열기", true);
        Add("탐색기에서 위치 보기", false);
        return menu;
    }

    private void OnListContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (snapshot is null || sender is not ListView list) return;
        bool positioned = e.TryGetPosition(list, out var point);
        object? row = null;
        for (var element = e.OriginalSource as DependencyObject; element is not null && element != list;
            element = VisualTreeHelper.GetParent(element))
        {
            if (element is FrameworkElement { DataContext: EntryRow or FolderRow } item)
            { row = item.DataContext; break; }
        }
        // Keyboard context requests do not have a pointer position. Blank-space right
        // clicks must never operate on a previously selected, unrelated item.
        if (row is null && !positioned) row = list.SelectedItem;
        int id = row switch { EntryRow entry => entry.Id, FolderRow directory => directory.Id, _ => -1 };
        if (id < 0 || id >= snapshot.Nodes.Count) return;
        list.SelectedItem = row;
        Select(id);
        var menu = CreateExplorerMenu(snapshot, id);
        if (positioned) menu.ShowAt(list, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(list);
        e.Handled = true;
    }

    private void OnMapContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (snapshot is null) return;
        bool positioned = e.TryGetPosition(Map, out var point);
        int id = positioned ? tiles.Where(t => t.Contains(point.X, point.Y)).Select(t => t.Item.NodeId).DefaultIfEmpty(-1).First() : selected;
        if (id < 0 || id >= snapshot.Nodes.Count) return;
        Select(id);
        var menu = CreateExplorerMenu(snapshot, id);
        if (positioned) menu.ShowAt(Map, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(Map);
        e.Handled = true;
    }
}
