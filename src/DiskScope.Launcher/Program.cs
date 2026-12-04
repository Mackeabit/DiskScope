using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DiskScope.Launcher;

internal static class Program
{
    // The SDK apphost binds this assembly inside app/, alongside the private runtime.
    // Keep the WinUI executable and its native resources together in that directory.
    private static int Main(string[] args)
    {
        string directory = AppContext.BaseDirectory;
        string executable = Path.Combine(directory, "DiskScope.App.exe");
        try
        {
            if (!File.Exists(executable))
                throw new FileNotFoundException("app 폴더를 포함해 ZIP 전체를 압축 해제해 주세요.", executable);
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = directory
            };
            foreach (string argument in args) start.ArgumentList.Add(argument);
            using Process process = Process.Start(start)
                ?? throw new Win32Exception("DiskScope를 시작하지 못했습니다.");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or Win32Exception or UnauthorizedAccessException)
        {
            MessageBox(0, "DiskScope를 열지 못했습니다.\n\n" + exception.Message,
                "DiskScope", 0x10);
            return 1;
        }
    }

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint window, string text, string caption, uint type);
}
