using System.Buffers.Binary;
using System.Text;
using DiskScope.Core;
using DiskScope.Windows;
using Microsoft.Win32.SafeHandles;

namespace DiskScope.Verification;

internal static class DirectoryEnumerationRegression
{
    internal static async Task Run(string output, Action<string, bool, object?> check)
    {
        foreach (int header in new[] { 64, 68 })
        {
            // Explicitly packed records, including a final record without trailing padding.
            byte[] records = Records(header, ".", "..", "한글-🙂.bin", "A", "a");
            var parsed = DirectoryEnumeration.Parse(records, records.Length, header).ToArray();
            check($"directory layout {header}: UTF-16, dot exclusion, case and final record", 
                parsed.Select(x => x.Name).SequenceEqual(["한글-🙂.bin", "A", "a"]) &&
                parsed.All(x => x.Length == 1234 && x.Attributes == 32 && x.LastWrite == 5678), parsed);

            bool Rejected(byte[] data, int count)
            {
                try { DirectoryEnumeration.Parse(data, count, header).ToArray(); return false; }
                catch (InvalidDataException) { return true; }
            }
            byte[] valid = Records(header, "safe.bin");
            var cases = new List<byte[]>();
            foreach (uint length in new uint[] { 0, 1, uint.MaxValue, 4096 })
            {
                byte[] data = (byte[])valid.Clone(); Put32(data, 60, length); cases.Add(data);
            }
            foreach (uint next in new uint[] { 8, 73, uint.MaxValue, 65536 })
            {
                byte[] data = (byte[])valid.Clone(); Put32(data, 0, next); cases.Add(data);
            }
            byte[] negative = (byte[])valid.Clone(); BinaryPrimitives.WriteInt64LittleEndian(negative.AsSpan(40), -1); cases.Add(negative);
            cases.Add(Records(header, "bad/name")); cases.Add(Records(header, "bad:name")); cases.Add(Records(header, "bad\0name"));
            check($"directory layout {header}: invalid lengths, offsets, sizes and names rejected", 
                cases.All(data => Rejected(data, data.Length)), cases.Count);
            check($"directory layout {header}: returned byte count excludes stale buffer tail", 
                Rejected(valid, header + 2) && Rejected(valid, header - 1) && Rejected(valid, valid.Length + 1), null);
            byte[] overlap = Records(header, "long-name.bin", "second.bin"); Put32(overlap, 0, (uint)(header + (8 - header % 8) % 8));
            check($"directory layout {header}: overlapping records rejected", Rejected(overlap, overlap.Length), null);
        }

        string root = Path.Combine(output, "enumeration-recovery");
        string broken = Path.Combine(root, "broken"), healthy = Path.Combine(root, "healthy");
        Directory.CreateDirectory(broken); Directory.CreateDirectory(healthy);
        File.WriteAllBytes(Path.Combine(broken, "first.bin"), new byte[1234]);
        File.WriteAllBytes(Path.Combine(broken, "second.bin"), new byte[4321]);
        File.WriteAllBytes(Path.Combine(healthy, "sibling.bin"), new byte[777]);
        string Name(SafeFileHandle handle)
        {
            var path = new StringBuilder(32768);
            uint length = NativeMethods.GetFinalPathNameByHandleW(handle, path, (uint)path.Capacity, 0);
            if (length == 0 || length >= path.Capacity) throw new InvalidOperationException("Cannot identify fixture handle.");
            return Path.GetFileName(path.ToString());
        }
        int recoveries = 0;
        IEnumerable<DirectoryEntry> CorruptAfterOne(SafeFileHandle handle, CancellationToken token, byte[] buffer)
        {
            if (Name(handle) != "broken")
            {
                foreach (var entry in DirectoryEnumeration.Full(handle, token, buffer)) yield return entry;
                yield break;
            }
            // Consume a genuine native batch first, then expose a valid child followed
            // by a malformed record. Recovery must restart rather than resume this cursor.
            var first = DirectoryEnumeration.Full(handle, token, buffer).First();
            yield return first;
            byte[] bad = Records(68, "bad.bin"); Put32(bad, 60, uint.MaxValue);
            foreach (var entry in DirectoryEnumeration.Parse(bad, bad.Length, 68)) yield return entry;
        }
        IEnumerable<DirectoryEntry> Recover(SafeFileHandle handle, CancellationToken token, byte[] buffer)
        {
            recoveries++;
            foreach (var entry in DirectoryEnumeration.Compatible(handle, token, buffer)) yield return entry;
        }
        var repaired = await new DirectoryScanner(CorruptAfterOne, Recover).ScanAsync([root]);
        check("malformed full-directory response retries same handle without duplicate accounting",
            recoveries == 1 && repaired.Total.FileCount == 3 && repaired.Total.LogicalBytes == 6332 &&
            repaired.Total.UnknownLogical == 0 && repaired.Total.UnknownAllocation == 0 && repaired.Total.IssueCount == 0 &&
            repaired.Nodes.Select((_, i) => repaired.PathOf(i)).Distinct(StringComparer.Ordinal).Count() == repaired.Nodes.Count,
            repaired.Total);

        IEnumerable<DirectoryEntry> CorruptFallback(SafeFileHandle handle, CancellationToken token, byte[] buffer)
        {
            token.ThrowIfCancellationRequested();
            yield return new("second.bin", 32, 4321, 0);
            throw new InvalidDataException("Injected fallback response failure.");
        }
        var partial = await new DirectoryScanner(CorruptAfterOne, CorruptFallback).ScanAsync([root]);
        int brokenId = Enumerable.Range(0, partial.Nodes.Count).Single(i => partial.PathOf(i) == broken);
        check("both enumeration paths fail: preserve children, scan sibling, mark folder incomplete",
            partial.Total.FileCount >= 2 && partial.Total.LogicalBytes >= 2011 &&
            partial.Nodes.Any(n => n.Name == "sibling.bin" && n.Metadata.State == EntryState.Complete) &&
            partial.Nodes[brokenId].Metadata.State.HasFlag(EntryState.NotEnumerated | EntryState.IoError) &&
            partial.Nodes[brokenId].Metadata.NativeError == 13 && partial.Total.UnknownLogical == 1 &&
            partial.Total.UnknownAllocation == 1, partial.Total);

        var native = await new DirectoryScanner(DirectoryEnumeration.Compatible, DirectoryEnumeration.Compatible).ScanAsync([root]);
        check("native compatibility path agrees with ordinary scan on real files", 
            native.Total == repaired.Total, new { native = native.Total, repaired = repaired.Total });

        string wide = Path.Combine(output, "enumeration-batches"); Directory.CreateDirectory(wide);
        for (int i = 0; i < 1500; i++) File.WriteAllBytes(Path.Combine(wide, $"항목-{i:D4}.bin"), new byte[i % 3]);
        var wideScan = await new DirectoryScanner(DirectoryEnumeration.Compatible, DirectoryEnumeration.Compatible).ScanAsync([wide]);
        check("native compatibility path spans multiple batches without missing or repeated entries", 
            wideScan.Total.FileCount == 1500 && wideScan.Total.LogicalBytes == 1500 && wideScan.Total.IssueCount == 0, wideScan.Total);
        string empty = Path.Combine(output, "enumeration-empty"); Directory.CreateDirectory(empty);
        var emptyScan = await new DirectoryScanner(DirectoryEnumeration.Compatible, DirectoryEnumeration.Compatible).ScanAsync([empty]);
        check("native compatibility path handles empty directory", emptyScan.Total.FileCount == 0 && emptyScan.Total.IssueCount == 0, emptyScan.Total);

        using var cancel = new CancellationTokenSource();
        IEnumerable<DirectoryEntry> CancelBeforeRecovery(SafeFileHandle handle, CancellationToken token, byte[] buffer)
        {
            cancel.Cancel();
            foreach (var entry in DirectoryEnumeration.Parse(new byte[1], 1, 68)) yield return entry;
        }
        var cancelled = await new DirectoryScanner(CancelBeforeRecovery, Recover).ScanAsync([root], cancellationToken: cancel.Token);
        check("cancellation during recovery returns incomplete snapshot and closes worker", 
            cancelled.Cancelled && cancelled.Total.FileCount == 0 && cancelled.Total.UnknownLogical > 0, cancelled.Total);
    }

    private static byte[] Records(int header, params string[] names)
    {
        var sizes = names.Select((name, i) => i == names.Length - 1 ? header + name.Length * 2 : (header + name.Length * 2 + 7) / 8 * 8).ToArray();
        byte[] data = new byte[sizes.Sum()]; int offset = 0;
        for (int i = 0; i < names.Length; i++)
        {
            Put32(data, offset, i == names.Length - 1 ? 0 : (uint)sizes[i]);
            BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(offset + 24), 5678);
            BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(offset + 40), 1234);
            Put32(data, offset + 56, 32); Put32(data, offset + 60, (uint)(names[i].Length * 2));
            Encoding.Unicode.GetBytes(names[i]).CopyTo(data, offset + header); offset += sizes[i];
        }
        return data;
    }
    private static void Put32(byte[] data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
}
