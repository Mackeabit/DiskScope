using System.Runtime.InteropServices;

namespace DiskScope.Windows;

/// <summary>Explicit user actions only: open folders or select items without executing files.</summary>
public static class ExplorerLauncher
{
    public static async Task OpenAsync(string path, bool openFolder)
    {
        path = PathPolicy.Normalize(path);
        // Check the live path, not the scan's historical attributes. Do not silently open Home.
        var attributes = await Task.Run(() => File.GetAttributes(path));
        if (openFolder)
        {
            if (!attributes.HasFlag(FileAttributes.Directory))
                throw new IOException("폴더가 아닌 항목으로 변경되었습니다. 다시 스캔해 주세요.");
            var folder = await global::Windows.Storage.StorageFolder.GetFolderFromPathAsync(path);
            if (!await global::Windows.System.Launcher.LaunchFolderAsync(folder))
                throw new IOException("Windows 탐색기가 폴더 열기 요청을 처리하지 못했습니다.");
            return;
        }

        // Explorer's /select command-line parsing is sensitive to spaces and commas.
        // A shell item ID identifies the exact item, independently of command-line quoting.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            bool initialized = false;
            nint item = 0;
            try
            {
                Marshal.ThrowExceptionForHR(CoInitializeEx(0, 2)); // COINIT_APARTMENTTHREADED
                initialized = true;
                Marshal.ThrowExceptionForHR(SHParseDisplayName(path, 0, out item, 0, out _));
                Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, 0, 0));
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
            finally
            {
                if (item != 0) Marshal.FreeCoTaskMem(item);
                if (initialized) CoUninitialize();
            }
        }) { IsBackground = true, Name = "DiskScope Explorer selection" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        await completion.Task;
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string path, nint bindContext, out nint item, uint attributes, out uint resultAttributes);
    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(nint folder, uint count, nint items, uint flags);
}
