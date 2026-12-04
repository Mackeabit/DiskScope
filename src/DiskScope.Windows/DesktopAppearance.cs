using System.Runtime.InteropServices;

namespace DiskScope.Windows;

public static class DesktopAppearance
{
    [StructLayout(LayoutKind.Sequential)] private struct HighContrast { public uint Size, Flags; public nint Scheme; }
    public static bool IsHighContrast()
    {
        var value = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        return SystemParametersInfoW(0x42, value.Size, ref value, 0) && (value.Flags & 1) != 0;
    }
    public static uint SystemColor(bool foreground) => GetSysColor(foreground ? 8 : 5);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SystemParametersInfoW(uint action, uint size, ref HighContrast value, uint flags);
    [DllImport("user32.dll")] private static extern uint GetSysColor(int index);
}
