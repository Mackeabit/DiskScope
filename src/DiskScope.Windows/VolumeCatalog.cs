using System.Runtime.InteropServices;
using System.Text;
using DiskScope.Core;

namespace DiskScope.Windows;

public static class VolumeCatalog
{
    public static IReadOnlyList<VolumeReading> LocalDrives() => DriveInfo.GetDrives()
        .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram)
        .Select(d => Read(d.Name)).ToArray();
    public static VolumeReading Read(string root)
    {
        var fs = new StringBuilder(64); var label = new StringBuilder(261);
        if (!NativeMethods.GetVolumeInformationW(root, label, (uint)label.Capacity, out _, out _, out _, fs, 64)) label.Clear();
        if (!NativeMethods.GetDiskFreeSpaceExW(root, out _, out ulong total, out ulong free))
            return new(root, fs.ToString(), null, null, DateTimeOffset.Now, Marshal.GetLastWin32Error(), label.ToString());
        return new(root, fs.ToString(), checked((long)total), checked((long)free), DateTimeOffset.Now, Label: label.ToString());
    }
}
