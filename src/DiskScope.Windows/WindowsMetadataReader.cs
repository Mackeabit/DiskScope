using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using DiskScope.Core;
using Microsoft.Win32.SafeHandles;

namespace DiskScope.Windows;

public sealed class WindowsMetadataReader
{
    internal const uint SkipAttributes = 0x400u | 0x1000u | 0x40000u | 0x400000u;
    private readonly byte[] basic = new byte[40], standard = new byte[24], identity = new byte[24];
    private byte[] streams = new byte[4096];
    private readonly byte[] startingVcn = new byte[8], extent = new byte[32];

    public FileMetadata Inspect(string path)
    {
        path = PathPolicy.Normalize(path);
        var volume = new VolumeContext(NativeMethods.ResolveDevice(path), Ntfs: false);
        using var handle = NativeMethods.Open(path, device: volume.Device);
        return Inspect(handle, path, null, volume, out _, out _);
    }

    internal FileMetadata Inspect(SafeFileHandle handle, string path, out uint attributes, out long lastWrite) =>
        Inspect(handle, path, null, null, out attributes, out lastWrite);

    // name == null: parent is the file's own full path. Otherwise the path is built only
    // when a named stream has to be opened, which is rare.
    internal FileMetadata Inspect(SafeFileHandle handle, string parent, string? name, VolumeContext? volume,
        out uint attributes, out long lastWrite)
    {
        Query(handle, 0, basic); Query(handle, 1, standard);
        attributes = U32(basic, 32); lastWrite = I64(basic, 16);
        bool directory = standard[21] != 0;
        if ((attributes & SkipAttributes) != 0) return Skipped(attributes, null);
        long defaultLength = directory ? 0 : Nonnegative(I64(standard, 8));
        uint linkCount = U32(standard, 16);
        FileIdentity? id = TryIdentity(handle);
        EntryState state = id is null ? EntryState.IdentityUnknown : EntryState.Complete;
        if (standard[20] != 0) state |= EntryState.Changed;
        long? logical = null, allocated = null; int count = 0, error = 0;
        try
        {
            bool hasStreams = ReadStreams(handle);
            if (hasStreams)
            {
                bool ntfs = volume?.Ntfs == true;
                var totals = ParseStreams(streams, (stream, size, allocation) =>
                {
                    if (allocation == 0) return 0;
                    if (stream == "::$DATA") return NonResidentAllocation(handle, allocation, ntfs);
                    string path = name is null ? parent : Path.Combine(parent, name);
                    using var opened = NativeMethods.Open(path + stream, device: volume?.Device);
                    if (id is null || TryIdentity(opened) != id) throw new Win32Exception(1006, "Stream identity changed.");
                    Query(opened, 1, standard);
                    if (I64(standard, 8) != size) throw new Win32Exception(1006, "Stream length changed.");
                    return NonResidentAllocation(opened, allocation, ntfs);
                });
                logical = totals.Logical; allocated = totals.Allocated; count = totals.Count;
                if (!directory && totals.DefaultLength != defaultLength)
                    state |= EntryState.Changed;
            }
            else if (directory) { logical = 0; allocated = 0; }
            else state |= EntryState.StreamsUnknown | EntryState.AllocationUnknown;
        }
        catch (Win32Exception ex)
        {
            error = ex.NativeErrorCode;
            state |= EntryState.StreamsUnknown | EntryState.AllocationUnknown | ErrorState(error);
        }
        // Bounded second metadata query detects changes during stream collection.
        Query(handle, 1, standard); Query(handle, 0, basic);
        if ((!directory && I64(standard, 8) != defaultLength) || I64(basic, 16) != lastWrite ||
            U32(basic, 32) != attributes || standard[20] != 0) state |= EntryState.Changed;
        if (state.HasFlag(EntryState.Changed)) { allocated = null; state |= EntryState.AllocationUnknown; }
        return new(defaultLength, logical, allocated, id, linkCount, count, state, error);
    }

    internal FileIdentity? TryIdentity(SafeFileHandle handle)
    {
        if (!NativeMethods.GetFileInformationByHandleEx(handle, 18, identity, (uint)identity.Length)) return null;
        ulong low = U64(identity, 8), high = U64(identity, 16);
        return low == 0 && high == 0 ? null : new(U64(identity, 0), low, high);
    }
    private bool ReadStreams(SafeFileHandle handle)
    {
        while (!NativeMethods.GetFileInformationByHandleEx(handle, 7, streams, (uint)streams.Length))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 38) return false; // ERROR_HANDLE_EOF: e.g. a directory without $DATA.
            if (error is not (122 or 234) || streams.Length >= 1024 * 1024) throw new Win32Exception(error);
            streams = new byte[streams.Length * 2];
        }
        return true;
    }

    private long NonResidentAllocation(SafeFileHandle handle, long allocation, bool ntfs)
    {
        // NTFS reports resident $DATA in 8-byte MFT units via FILE_STREAM_INFO.
        // Only streams with actual extents receive a separate data-cluster charge.
        // An NTFS file record is at most 4 KiB, so a stream charged 4 KiB or more is
        // never resident and the retrieval-pointer probe would return the same value.
        if (ntfs && allocation >= 4096) return allocation;
        bool success = NativeMethods.DeviceIoControl(handle, 0x90073, startingVcn, 8, extent, extent.Length, out int returned, 0);
        int error = success ? 0 : Marshal.GetLastWin32Error();
        if (error == 38) return 0; // Resident / no extents; no file content is read.
        if (!success && error != 234) throw new Win32Exception(error);
        if (returned < 32 || U32(extent, 0) < 1 || I64(extent, 8) < 0 || I64(extent, 16) <= I64(extent, 8))
            throw new InvalidDataException("Invalid retrieval-pointer response.");
        return allocation;
    }

    internal static (long Logical, long Allocated, int Count, long? DefaultLength) ParseStreams(byte[] data,
        Func<string, long, long, long>? allocationFor = null)
    {
        long logical = 0, allocated = 0; int count = 0, offset = 0; long? defaultLength = null;
        while (true)
        {
            if (offset > data.Length - 24) throw new InvalidDataException("Truncated FILE_STREAM_INFO.");
            int next = checked((int)U32(data, offset)), length = checked((int)U32(data, offset + 4));
            if (length < 0 || (length & 1) != 0 || length > data.Length - offset - 24 ||
                (next != 0 && (next < 24 + length || next % 8 != 0 || next > data.Length - offset - 24)))
                throw new InvalidDataException("Invalid FILE_STREAM_INFO bounds.");
            string name = System.Text.Encoding.Unicode.GetString(data, offset + 24, length);
            if (!name.StartsWith(':') || !name.EndsWith(":$DATA", StringComparison.Ordinal) ||
                name.IndexOfAny(['\\', '/', '\0']) >= 0) throw new InvalidDataException("Unsupported stream name.");
            long size = Nonnegative(I64(data, offset + 8)), allocation = Nonnegative(I64(data, offset + 16));
            allocation = allocationFor?.Invoke(name, size, allocation) ?? allocation;
            logical = checked(logical + size); allocated = checked(allocated + allocation); count++;
            if (name == "::$DATA") defaultLength = size;
            if (next == 0) break;
            offset = checked(offset + next);
        }
        return (logical, allocated, count, defaultLength);
    }
    internal static FileMetadata Skipped(uint attributes, long? defaultLength) => new(defaultLength, null, null,
        null, 0, 0, (attributes & 0x400u) != 0 ? EntryState.ReparseSkipped | EntryState.AllocationUnknown |
        EntryState.StreamsUnknown : EntryState.CloudSkipped | EntryState.AllocationUnknown | EntryState.StreamsUnknown);
    internal static EntryState ErrorState(int error) => error switch
    {
        5 => EntryState.Denied,
        2 or 3 or 303 => EntryState.Missing,
        1 or 50 or 87 => EntryState.Unsupported,
        1920 or 4390 or 4392 or 4395 or 681 => EntryState.ReparseSkipped,
        _ => EntryState.IoError
    };
    internal static FileMetadata Failed(int error, long? defaultLength = null) => new(defaultLength, null, null,
        null, 0, 0, ErrorState(error) | EntryState.IdentityUnknown | EntryState.AllocationUnknown | EntryState.StreamsUnknown, error);
    internal static void Query(SafeFileHandle h, int kind, byte[] data)
    {
        if (!NativeMethods.GetFileInformationByHandleEx(h, kind, data, (uint)data.Length))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    internal static long Nonnegative(long value) => value >= 0 ? value : throw new InvalidDataException("Negative size.");
    internal static long I64(byte[] data, int offset) => BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(offset));
    internal static ulong U64(byte[] data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));
    internal static uint U32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
}
