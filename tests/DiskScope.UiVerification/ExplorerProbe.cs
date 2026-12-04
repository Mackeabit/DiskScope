using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DiskScope.App;

public sealed partial class MainWindow
{
    private async Task RunExplorerVerification(string reportPath)
    {
        Title = "DiskScope · 탐색기 연동 검증";
        string output = Path.GetDirectoryName(Path.GetFullPath(reportPath))!;
        string fixture = Path.Combine(output, "폴더, 공백 (검증)");
        if (Directory.Exists(fixture)) throw new IOException("Use a fresh verification output directory.");
        Directory.CreateDirectory(fixture);
        string subfolder = Path.Combine(fixture, "하위 폴더, A");
        Directory.CreateDirectory(subfolder);
        string first = Path.Combine(fixture, "첫 번째, 파일.bin"), second = Path.Combine(fixture, "다른 파일.bin");
        string missing = Path.Combine(fixture, "이동 전.bin");
        File.WriteAllBytes(first, new byte[4096]);
        File.WriteAllBytes(second, new byte[8192]);
        File.WriteAllBytes(missing, new byte[1024]);
        var checks = new List<object>(); int failures = 0;
        void Check(string name, bool passed, object? evidence = null)
        { checks.Add(new { name, passed, evidence }); if (!passed) failures++; }
        try
        {
            PathBox.Text = fixture; await StartScan();
            var data = snapshot!;
            int Find(string name) => data.Children(data.Roots[0]).Single(id => data.Nodes[id].Name == name);
            int firstId = Find(Path.GetFileName(first)), secondId = Find(Path.GetFileName(second));
            int folderId = Find(Path.GetFileName(subfolder)), missingId = Find(Path.GetFileName(missing));
            Check("snapshot age and rescan action visible", Model.SnapshotNotice.Contains("외부 삭제") && Model.ScanAction == "다시 스캔");
            Check("toolbar opens current directory without selection", await RevealCurrent(), Model.Status);
            Select(firstId);
            Check("toolbar selects exact file with spaces commas Unicode", await RevealCurrent(), Model.Status);
            var fileMenu = CreateExplorerMenu(data, firstId);
            Check("file context menu has location action", fileMenu.Items.Count == 1 &&
                ((MenuFlyoutItem)fileMenu.Items[0]).Text == "탐색기에서 위치 보기");
            var captured = (ExplorerAction)((MenuFlyoutItem)fileMenu.Items[0]).Tag;
            Select(secondId);
            Check("context action keeps clicked target after selection changes", await ExecuteExplorerAction(captured) &&
                Model.Status.EndsWith(first, StringComparison.Ordinal), Model.Status);
            var directoryMenu = CreateExplorerMenu(data, folderId);
            Check("directory menu offers contents and parent selection", directoryMenu.Items.Count == 2);
            Check("folder contents launch", await ExecuteExplorerAction((ExplorerAction)((MenuFlyoutItem)directoryMenu.Items[0]).Tag), Model.Status);
            Check("folder parent selection", await ExecuteExplorerAction((ExplorerAction)((MenuFlyoutItem)directoryMenu.Items[1]).Tag), Model.Status);
            File.Move(missing, missing + ".moved"); // Only a file created by this fixture; no deletion.
            bool openedMissing = await ExecuteExplorerAction(new(data.PathOf(missingId), false));
            Check("missing live path reports rescan instead of opening Home", !openedMissing &&
                Model.Status.Contains("현재 경로가 없습니다") && Model.Status.Contains("다시 스캔"), Model.Status);
            Check("external change does not silently alter scan totals", snapshot == data && data.Total.LogicalBytes == 13312 && data.Nodes[missingId].Name == "이동 전.bin");
            await StartScan();
            Check("rescan reflects external rename", snapshot!.Nodes.All(node => node.Name != "이동 전.bin") &&
                snapshot.Nodes.Any(node => node.Name == "이동 전.bin.moved") && snapshot.Total.LogicalBytes == 13312);
            Check("context action remains bound across rescan", await ExecuteExplorerAction(captured) && Model.Status.EndsWith(first, StringComparison.Ordinal));
            await Task.Delay(150);
            await CaptureUi(Path.Combine(output, "results.png"));
            var menu = CreateExplorerMenu(snapshot, snapshot.Children(folder).Single(id => snapshot.Nodes[id].Name == Path.GetFileName(subfolder)));
            menu.ShowAt(Entries); await Task.Delay(100);
            Check("native MenuFlyout displays", menu.IsOpen);
            await CaptureUi(Path.Combine(output, "context-menu.png"));
            menu.Hide();
            Select(snapshot.Children(folder).Single(id => snapshot.Nodes[id].Name == Path.GetFileName(first)));
            await RevealCurrent(); // Leave this exact item selected for independent native Explorer inspection.
        }
        catch (Exception ex) { Check("unhandled Explorer verification error", false, ex.ToString()); }
        File.WriteAllText(reportPath, JsonSerializer.Serialize(new
        {
            date = DateTimeOffset.Now, failures, checks, fixture, expectedExplorerSelection = first,
            note = "Actual WinUI controls and Windows shell calls. In-process menu action tests; native right-click/keyboard and Explorer selection require separate observation. Fixture only renamed its own file."
        }, new JsonSerializerOptions { WriteIndented = true }));
        Model.Status = $"탐색기 연동 검증 {(failures == 0 ? "PASS" : "FAIL")} · {checks.Count}개";
    }
}
