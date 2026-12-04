using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskScope.Windows;

// NT device path of one scanned drive letter, resolved once per scan. Ntfs enables the
// resident-stream shortcut in WindowsMetadataReader.
internal sealed record VolumeContext(string Device, bool Ntfs);

internal static class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)] private struct UnicodeString { public ushort Length, MaximumLength; public nint Buffer; }
    [StructLayout(LayoutKind.Sequential)] private struct ObjectAttributes
    { public int Length; public nint RootDirectory, ObjectName; public uint Attributes; public nint SecurityDescriptor, SecurityQualityOfService; }
    [StructLayout(LayoutKind.Sequential)] internal struct IoStatusBlock { public nint Status; public nuint Information; }

    // Resolve the DOS drive alias first: OBJ_DONT_REPARSE also rejects the C: object
    // manager symbolic link. Filesystem reparse points remain blocked below the device.
    // Any local volume device is accepted (disk, RAM disk, encrypted container, optical);
    // SUBST letters are followed to their drive; network redirectors are refused.
    internal static string ResolveDevice(string fullPath)
    {
        string drive = fullPath[..2], suffix = "";
        for (int depth = 0; depth < 8; depth++)
        {
            var device = new StringBuilder(1024);
            if (QueryDosDeviceW(drive, device, device.Capacity) == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            string target = device.ToString();
            if (target.Length >= 6 && target.StartsWith(@"\??\", StringComparison.Ordinal) &&
                char.IsAsciiLetter(target[4]) && target[5] == ':' && (target.Length == 6 || target[6] == '\\'))
            {
                suffix = target[6..].TrimEnd('\\') + suffix; drive = target[4..6];
                continue;
            }
            if (!target.StartsWith(@"\Device\", StringComparison.Ordinal) || IsRedirector(target))
                throw new Win32Exception(50, "Unsupported device mapping.");
            return target + suffix;
        }
        throw new Win32Exception(50, "Unsupported device mapping.");
    }

    private static bool IsRedirector(string device) =>
        device.StartsWith(@"\Device\Mup", StringComparison.OrdinalIgnoreCase) ||
        device.Contains("Redirector", StringComparison.OrdinalIgnoreCase) ||
        device.StartsWith(@"\Device\RdpDr", StringComparison.OrdinalIgnoreCase) ||
        device.StartsWith(@"\Device\P9Rdr", StringComparison.OrdinalIgnoreCase) ||
        device.StartsWith(@"\Device\VBoxMiniRdr", StringComparison.OrdinalIgnoreCase);

    // FILE_OPEN only; attribute-only access for files. OBJ_DONT_REPARSE rejects a reparse
    // anywhere in the path, including ancestors replaced while a live scan is running.
    internal static SafeFileHandle Open(string fullPath, bool enumerate = false, string? device = null)
    {
        string nativePath = (device ?? ResolveDevice(fullPath)) + fullPath[2..];
        return OpenNative(0, nativePath, enumerate);
    }

    // Opens one directory entry by name relative to an identity-checked directory handle.
    // The name is a single component, so no ancestor is re-parsed; OBJ_DONT_REPARSE
    // still refuses the entry itself if it became a reparse point after enumeration.
    internal static SafeFileHandle OpenRelative(SafeFileHandle directory, string name, bool enumerate = false)
    {
        bool added = false;
        try
        {
            directory.DangerousAddRef(ref added);
            return OpenNative(directory.DangerousGetHandle(), name, enumerate);
        }
        finally { if (added) directory.DangerousRelease(); }
    }

    private static SafeFileHandle OpenNative(nint root, string name, bool enumerate)
    {
        if (name.Length > 32760) throw new PathTooLongException();
        nint text = Marshal.StringToHGlobalUni(name), unicodeName = 0;
        try
        {
            var unicode = new UnicodeString { Length = checked((ushort)(name.Length * 2)),
                MaximumLength = checked((ushort)(name.Length * 2 + 2)), Buffer = text };
            unicodeName = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            Marshal.StructureToPtr(unicode, unicodeName, false);
            var attributes = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>(), RootDirectory = root,
                ObjectName = unicodeName, Attributes = 0x1000 }; // OBJ_DONT_REPARSE; preserve exact UTF-16 case.
            int status = NtOpenFile(out var handle, 0x80u | 0x100000u | (enumerate ? 1u : 0u),
                ref attributes, out _, 7, 0x20u | 0x400000u);
            // FILE_SYNCHRONOUS_IO_NONALERT | FILE_OPEN_NO_RECALL. FILE_DIRECTORY_FILE cannot be
            // combined with FILE_OPEN_NO_RECALL (STATUS_INVALID_PARAMETER), so list access
            // relies on the enumeration attributes and the identity/attribute re-checks.
            if (status < 0) { handle?.Dispose(); throw new Win32Exception(checked((int)RtlNtStatusToDosError(status))); }
            return handle;
        }
        finally { if (unicodeName != 0) Marshal.FreeHGlobal(unicodeName); Marshal.FreeHGlobal(text); }
    }

    // FILE_FS_DEVICE_INFORMATION.Characteristics & FILE_REMOTE_DEVICE.
    internal static bool IsRemote(SafeFileHandle handle)
    {
        byte[] info = new byte[8];
        return NtQueryVolumeInformationFile(handle, out _, info, (uint)info.Length, 4) >= 0 &&
            (BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(4)) & 0x10u) != 0;
    }

    // IOCTL_STORAGE_QUERY_PROPERTY / StorageDeviceSeekPenaltyProperty on a volume opened
    // with no data access. Null when the volume does not answer (spanned, SUBST, virtual).
    internal static bool? IncursSeekPenalty(string root)
    {
        if (root.Length < 2 || root[1] != ':') return null;
        using var volume = CreateFileW(@"\\.\" + root[..2], 0, 3, 0, 3, 0, 0);
        if (volume.IsInvalid) return null;
        byte[] query = new byte[12], descriptor = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, 7);
        if (!DeviceIoControl(volume, 0x2D1400, query, query.Length, descriptor, descriptor.Length, out int returned, 0) ||
            returned < 9) return null;
        return descriptor[8] != 0;
    }

    internal static byte[] Query(SafeFileHandle handle, int kind, int size)
    {
        byte[] buffer = new byte[size];
        if (!GetFileInformationByHandleEx(handle, kind, buffer, (uint)size))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return buffer;
    }

    [DllImport("ntdll.dll")] private static extern int NtOpenFile(out SafeFileHandle handle, uint access,
        ref ObjectAttributes attributes, out IoStatusBlock status, uint share, uint options);
    [DllImport("ntdll.dll")] private static extern int NtQueryVolumeInformationFile(SafeFileHandle handle,
        out IoStatusBlock status, [Out] byte[] buffer, uint length, int informationClass);
    [DllImport("ntdll.dll")] internal static extern uint RtlNtStatusToDosError(int status);
    [DllImport("ntdll.dll")] internal static extern int NtQueryDirectoryFile(SafeFileHandle handle,
        nint eventHandle, nint apcRoutine, nint apcContext, out IoStatusBlock status,
        [Out] byte[] buffer, uint length, int informationClass, byte returnSingleEntry, nint fileName, byte restartScan);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetFileInformationByHandleEx(
        SafeFileHandle handle, int kind, [Out] byte[] buffer, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetDiskFreeSpaceExW(string path,
        out ulong available, out ulong total, out ulong free);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetVolumeInformationW(string root,
        StringBuilder? label, uint labelSize, out uint serial, out uint maxName, out uint flags,
        StringBuilder fileSystem, uint fileSystemSize);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern uint GetDriveTypeW(string root);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string device, StringBuilder target, int capacity);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool DeviceIoControl(SafeFileHandle handle,
        uint code, byte[] input, int inputSize, [Out] byte[] output, int outputSize, out int returned, nint overlapped);
}
