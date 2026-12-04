using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static DiskScope.Windows.WindowsMetadataReader;

namespace DiskScope.Windows;

internal readonly record struct DirectoryEntry(string Name, uint Attributes, long Length, long LastWrite)
{ public bool IsDirectory => (Attributes & 16) != 0; }

internal static class DirectoryEnumeration
{
    internal static IEnumerable<DirectoryEntry> Full(SafeFileHandle handle, CancellationToken token, byte[] buffer)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!NativeMethods.GetFileInformationByHandleEx(handle, 14, buffer, (uint)buffer.Length))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 18) yield break;
                throw new Win32Exception(error);
            }
            foreach (var entry in Parse(buffer, buffer.Length, 68))
            { token.ThrowIfCancellationRequested(); yield return entry; }
        }
    }

    internal static IEnumerable<DirectoryEntry> Compatible(SafeFileHandle handle, CancellationToken token, byte[] buffer)
    {
        bool restart = true;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            // FileDirectoryInformation has a different layout (no EaSize) and exposes
            // the actual byte count, unlike GetFileInformationByHandleEx. Use the same
            // safe synchronous handle; do not reopen a path or follow reparse points.
            int status = NativeMethods.NtQueryDirectoryFile(handle, 0, 0, 0, out var result,
                buffer, (uint)buffer.Length, 1, 0, 0, restart ? (byte)1 : (byte)0);
            if (status == unchecked((int)0x80000006) || (restart && status == unchecked((int)0xC000000F)))
                yield break; // STATUS_NO_MORE_FILES / empty directory's STATUS_NO_SUCH_FILE.
            if (status == unchecked((int)0x80000005) || status == unchecked((int)0xC0000023) ||
                (status == 0 && result.Information == 0))
            {
                if (buffer.Length >= 1024 * 1024) throw new Win32Exception(122, "Directory response exceeds buffer limit.");
                buffer = new byte[checked(buffer.Length * 2)];
                continue;
            }
            if (status != 0) throw new Win32Exception(checked((int)NativeMethods.RtlNtStatusToDosError(status)));
            if (result.Information > (nuint)buffer.Length) throw new InvalidDataException("Invalid directory response length.");
            foreach (var entry in Parse(buffer, checked((int)result.Information), 64))
            { token.ThrowIfCancellationRequested(); yield return entry; }
            restart = false;
        }
    }

    internal static IEnumerable<DirectoryEntry> Parse(byte[] buffer, int count, int header)
    {
        if (header is not (64 or 68)) throw new ArgumentOutOfRangeException(nameof(header));
        if (count < header || count > buffer.Length) throw new InvalidDataException("Truncated directory response.");
        int offset = 0;
        while (true)
        {
            int remaining = count - offset;
            if (remaining < header) throw new InvalidDataException("Truncated directory entry.");
            uint next = U32(buffer, offset), length = U32(buffer, offset + 60);
            if (length == 0 || (length & 1) != 0 || length > remaining - header ||
                (next != 0 && (next < header + length || (next & 7) != 0 || next > remaining - header)))
                throw new InvalidDataException($"Invalid directory entry bounds (offset={offset}, next={next}, nameBytes={length}, returned={count}, header={header}).");
            string name = Encoding.Unicode.GetString(buffer, offset + header, (int)length);
            if (name is not ("." or ".."))
            {
                if (name.IndexOfAny(['\\', '/', ':', '\0']) >= 0) throw new InvalidDataException("Invalid entry name.");
                yield return new(name, U32(buffer, offset + 56), Nonnegative(I64(buffer, offset + 40)), I64(buffer, offset + 24));
            }
            if (next == 0) yield break;
            offset += (int)next;
        }
    }
}
