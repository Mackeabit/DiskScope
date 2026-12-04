using DiskScope.Core;

namespace DiskScope.Verification;

internal static class AccountingRegression
{
    // A small independent group/rollup oracle checks the storage/grouping rewrite.
    // It deliberately includes duplicate IDs whose observed link count is only one.
    internal static void Run(Action<string, bool, object?> check)
    {
        var source = new List<ScanNode>(); var builder = new ScanBuilder();
        void Add(string name, int parent, bool directory, FileMetadata metadata)
        { source.Add(new(name, parent, directory, metadata)); builder.Add(name, parent, directory, metadata); }
        Add(@"C:\회계", -1, true, new(0, 0, 0, new(1, ulong.MaxValue, 3), 1, 0, EntryState.Complete));
        for (int d = 0; d < 12; d++)
            Add($"folder-{d:D2}", 0, true, new(0, 0, 0, new(1, (ulong)d, 4), 1, 0,
                d == 2 ? EntryState.Denied | EntryState.NotEnumerated : EntryState.Complete));
        for (int i = 0; i < 9301; i++)
        {
            int group = i % 1901;
            FileIdentity? identity = group % 53 == 0 ? null : new((ulong)(group % 3), (ulong)(group / 3), (ulong)(group % 5));
            long? logical = group % 47 == 0 ? null : group * 4096L;
            long? allocated = group % 41 == 0 ? null : group * 8192L;
            var state = EntryState.Complete;
            if (i % 97 == 0) { allocated = null; state |= EntryState.Changed | EntryState.AllocationUnknown; }
            if (i % 79 == 0 && logical.HasValue) logical++;
            Add($"{(i % 2 == 0 ? "가" : "A")}-{i:D5}.bin", 1 + i % 12, false,
                new(i % 43 == 0 ? null : logical, logical, allocated, identity, 1, 1, state));
        }
        var snapshot = builder.Publish(DateTimeOffset.Now);
        int count = source.Count; var owners = Enumerable.Repeat(-1, count).ToArray(); var expected = source.ToArray();
        string PathOf(int id)
        {
            var names = new List<string>();
            for (int current = id; current >= 0; current = source[current].Parent) names.Add(source[current].Name);
            names.Reverse(); return Path.Combine(names.ToArray());
        }
        foreach (var group in Enumerable.Range(0, count).Where(i => source[i].Metadata.Identity.HasValue)
            .GroupBy(i => source[i].Metadata.Identity!.Value))
        {
            int[] members = group.ToArray(); var first = source[members[0]].Metadata;
            bool changed = members.Any(i => source[i].Metadata.LogicalBytes != first.LogicalBytes || source[i].Metadata.AllocatedBytes != first.AllocatedBytes);
            bool known = !changed && members.All(i => source[i].Metadata.AllocatedBytes.HasValue && !source[i].Metadata.State.HasFlag(EntryState.Changed));
            int owner = members.OrderBy(PathOf, StringComparer.Ordinal).ThenBy(i => i).First();
            foreach (int i in members)
            {
                if (known) owners[i] = owner;
                if (changed) expected[i] = expected[i] with { Metadata = expected[i].Metadata with
                    { AllocatedBytes = null, State = expected[i].Metadata.State | EntryState.Changed | EntryState.AllocationUnknown } };
            }
        }
        var totals = new NodeTotals[count];
        for (int i = 0; i < count; i++)
        {
            var n = expected[i]; var m = n.Metadata;
            bool incompleteDirectory = n.IsDirectory && (m.State & (EntryState.NotEnumerated | EntryState.Denied |
                EntryState.Missing | EntryState.ReparseSkipped | EntryState.CloudSkipped | EntryState.IoError | EntryState.Changed)) != 0;
            bool unknownAllocation = owners[i] < 0 || incompleteDirectory;
            totals[i] = new(m.LogicalBytes ?? 0, owners[i] == i ? m.AllocatedBytes ?? 0 : 0,
                m.LogicalBytes is null || incompleteDirectory ? 1 : 0, unknownAllocation ? 1 : 0,
                m.State != EntryState.Complete || unknownAllocation ? 1 : 0, n.IsDirectory ? 0 : 1);
        }
        for (int i = count - 1; i > 0; i--)
        {
            int parent = source[i].Parent; var a = totals[parent]; var b = totals[i];
            totals[parent] = new(a.LogicalBytes + b.LogicalBytes, a.AllocatedBytes + b.AllocatedBytes,
                a.UnknownLogical + b.UnknownLogical, a.UnknownAllocation + b.UnknownAllocation,
                a.IssueCount + b.IssueCount, a.FileCount + b.FileCount);
        }
        bool equivalent = Enumerable.Range(0, count).All(i => snapshot.Nodes[i] == expected[i] &&
            snapshot.AllocationOwner(i) == owners[i] && snapshot.Totals(i) == totals[i] && snapshot.PathOf(i) == PathOf(i));
        check("blocked compact storage / full-identity accounting oracle", equivalent, new { count, snapshot.Total });

        builder.Update(4096, source[4096].Metadata with { LogicalBytes = 99, AllocatedBytes = 99 });
        builder.Add("appended.bin", 0, false, new(5, 5, 4096, new(7, 7, 7), 1, 1, EntryState.Complete));
        var next = builder.Publish(DateTimeOffset.Now);
        check("published snapshots survive builder update / append / second publish",
            snapshot.Nodes.Count == count && next.Nodes.Count == count + 1 && snapshot.Total == totals[0] &&
            Enumerable.Range(0, count).All(i => snapshot.Nodes[i] == expected[i]), null);

        var extremes = new ScanBuilder();
        var maximum = new FileMetadata(null, long.MaxValue - 1, long.MaxValue - 1,
            new(ulong.MaxValue, ulong.MaxValue, ulong.MaxValue), uint.MaxValue, int.MaxValue, EntryState.Complete, int.MaxValue);
        extremes.Add("maximum", -1, false, maximum); var big = extremes.Publish(DateTimeOffset.Now);
        check("compact fields preserve nullable sizes and full-width metadata", big.Nodes[0].Metadata == maximum &&
            big.Total.AllocatedBytes == long.MaxValue - 1, null);
        var zero = new ScanBuilder(); zero.Add("zero", -1, false, new(0, 0, 0, new(0, 0, 0), 1, 0, EntryState.Complete));
        var z = zero.Publish(DateTimeOffset.Now);
        check("all-zero file identity remains known", z.Total.UnknownAllocation == 0 && z.AllocationOwner(0) == 0, null);
    }
}
