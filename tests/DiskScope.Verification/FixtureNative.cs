using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskScope.Verification;

internal static class FixtureNative
{
    internal static void HardLink(string link, string target)
    { if (!CreateHardLinkW(link, target, 0)) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    internal static long Allocation(string path)
    {
        Marshal.SetLastPInvokeError(0);
        uint low = GetCompressedFileSizeW(@"\\?\" + path, out uint high);
        int error = Marshal.GetLastWin32Error();
        if (low == uint.MaxValue && error != 0) throw new Win32Exception(error);
        return checked((long)(((ulong)high << 32) | low));
    }
    internal static int ClusterSize(string root)
    {
        if (!GetDiskFreeSpaceW(root, out uint sectors, out uint bytes, out _, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return checked((int)(sectors * bytes));
    }
    internal static void Control(SafeFileHandle handle, uint code, byte[]? data = null)
    {
        if (!DeviceIoControl(handle, code, data, data?.Length ?? 0, 0, 0, out _, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    internal static void Junction(string path, string target)
    {
        Directory.CreateDirectory(path);
        using var handle = CreateFileW(path, 0x40000000, 7, 0, 3, 0x02200000, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + target), print = Encoding.Unicode.GetBytes(target);
        byte[] buffer = new byte[16 + substitute.Length + 2 + print.Length + 2];
        using var writer = new BinaryWriter(new MemoryStream(buffer));
        writer.Write(0xA0000003u); writer.Write(checked((ushort)(buffer.Length - 8))); writer.Write((ushort)0);
        writer.Write((ushort)0); writer.Write(checked((ushort)substitute.Length));
        writer.Write(checked((ushort)(substitute.Length + 2))); writer.Write(checked((ushort)print.Length));
        writer.Write(substitute); writer.Write((ushort)0); writer.Write(print); writer.Write((ushort)0);
        Control(handle, 0x900A4, buffer);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLinkW(string link, string target, nint security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string path, out uint high);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetDiskFreeSpaceW(string path, out uint sectors, out uint bytes, out uint free, out uint total);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeviceIoControl(SafeFileHandle handle, uint code,
        byte[]? input, int size, nint output, int outputSize, out int returned, nint overlapped);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
}
