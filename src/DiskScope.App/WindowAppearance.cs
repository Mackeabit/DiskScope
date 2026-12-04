using System.Runtime.InteropServices;
using DiskScope.Windows;

namespace DiskScope.App;

// Changes only this application's native caption. Standard move/resize and caption
// buttons remain owned by Windows. Unsupported systems keep their native appearance.
internal static class WindowAppearance
{
    internal static int ApplyDarkCaption(nint window)
    {
        int enabled = DesktopAppearance.IsHighContrast() ? 0 : 1;
        return DwmSetWindowAttribute(window, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
}
