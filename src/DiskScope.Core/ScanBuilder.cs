namespace DiskScope.Core;

// One worker owns the mutable builder; only a completed snapshot crosses to the UI.
public sealed class ScanBuilder
{
    private readonly NodeStore nodes = new();
    private readonly List<int> roots = [];
    public int Count => nodes.Count;
    public ScanNode this[int id] => nodes[id];
    public int Add(string name, int parent, bool directory, FileMetadata metadata)
    {
        Validate(metadata);
        if (parent < -1 || parent >= nodes.Count) throw new ArgumentOutOfRangeException(nameof(parent));
        int id = nodes.Count;
        nodes.Add(new(name, parent, directory, metadata));
        if (parent == -1) roots.Add(id);
        return id;
    }
    public void Update(int id, FileMetadata metadata) { Validate(metadata); nodes.Update(id, nodes[id] with { Metadata = metadata }); }
    private static void Validate(FileMetadata metadata)
    {
        if (metadata.DefaultBytes < 0 || metadata.LogicalBytes < 0 || metadata.AllocatedBytes < 0 || metadata.StreamCount < 0)
            throw new ArgumentOutOfRangeException(nameof(metadata), "Sizes and stream counts cannot be negative.");
    }
    public string PathOf(int id) => ScanSnapshot.BuildPath(nodes, id);

    public ScanSnapshot Publish(DateTimeOffset started, bool cancelled = false,
        VolumeReading[]? before = null, VolumeReading[]? after = null)
    {
        NodeStore data = nodes.SnapshotCopy();
        int[] owners = new int[data.Count]; Array.Fill(owners, -1);
        // Sorting compact integer indices groups every observed identity, including
        // link-count-1 observations and live changes, without a large hash table.
        int[] identities = new int[data.Count]; int identityCount = 0;
        for (int i = 0; i < data.Count; i++)
            if (data.HasIdentity(i)) identities[identityCount++] = i;
        Array.Sort(identities, 0, identityCount, new IdentityComparer(data));
        for (int start = 0; start < identityCount;)
        {
            int first = identities[start], end = start + 1, owner = first;
            var identity = data.Identity(first); var initial = data[first].Metadata;
            bool unknown = initial.AllocatedBytes is null || initial.State.HasFlag(EntryState.Changed), changed = false;
            while (end < identityCount && data.Identity(identities[end]) == identity)
            {
                int id = identities[end++]; var m = data[id].Metadata;
                bool inconsistent = initial.AllocatedBytes != m.AllocatedBytes || initial.LogicalBytes != m.LogicalBytes;
                unknown |= inconsistent || m.State.HasFlag(EntryState.Changed); changed |= inconsistent;
                int order = string.CompareOrdinal(ScanSnapshot.BuildPath(data, id), ScanSnapshot.BuildPath(data, owner));
                if (order < 0 || (order == 0 && id < owner)) owner = id;
            }
            for (int p = start; p < end; p++)
            {
                int id = identities[p];
                if (!unknown) owners[id] = owner;
                if (changed)
                {
                    var m = data[id].Metadata;
                    m = m with { State = m.State | EntryState.Changed | EntryState.AllocationUnknown,
                        AllocatedBytes = null };
                    data.Update(id, data[id] with { Metadata = m });
                }
            }
            start = end;
        }
        var totals = new NodeTotals[data.Count];
        for (int i = 0; i < data.Count; i++)
        {
            var m = data[i].Metadata;
            // An identity-less allocation cannot safely enter a UNIQUE total.
            bool unknownChildren = data[i].IsDirectory && (m.State & (EntryState.NotEnumerated | EntryState.Denied |
                EntryState.Missing | EntryState.ReparseSkipped | EntryState.CloudSkipped | EntryState.IoError | EntryState.Changed)) != 0;
            bool unknownAllocation = owners[i] < 0 || unknownChildren;
            totals[i] = new(m.LogicalBytes ?? 0, owners[i] == i ? m.AllocatedBytes ?? 0 : 0,
                m.LogicalBytes is null || unknownChildren ? 1 : 0, unknownAllocation ? 1 : 0,
                m.State != EntryState.Complete || unknownAllocation ? 1 : 0, data[i].IsDirectory ? 0 : 1);
        }
        for (int i = data.Count - 1; i >= 0; i--)
            if (data[i].Parent >= 0)
                totals[data[i].Parent] = ScanSnapshot.Add(totals[data[i].Parent], totals[i]);
        data.Freeze();
        return new(data, totals, owners, roots.ToArray(), started, cancelled, before ?? [], after ?? []);
    }
    private sealed class IdentityComparer(NodeStore data) : IComparer<int>
    {
        public int Compare(int a, int b)
        {
            var x = data.Identity(a); var y = data.Identity(b);
            int order = x.Volume.CompareTo(y.Volume);
            if (order == 0) order = x.High.CompareTo(y.High);
            if (order == 0) order = x.Low.CompareTo(y.Low);
            return order;
        }
    }
}
