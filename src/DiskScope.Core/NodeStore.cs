using System.Collections;

namespace DiskScope.Core;

// Bounded blocks avoid List<T> capacity doubling and a second full-size snapshot array.
// Snapshots share blocks until a builder/aggregate update needs a copy. No mutable
// array or reference escapes; later builder updates cannot modify a published view.
internal sealed class NodeStore : IReadOnlyList<ScanNode>
{
    private const int BlockShift = 12, BlockSize = 1 << BlockShift, BlockMask = BlockSize - 1;
    private sealed class Block(StoredNode[] items)
    {
        internal readonly StoredNode[] Items = items;
        internal bool Shared;
    }
    // Sizes are validated nonnegative at the builder boundary, so -1 preserves null
    // without three Nullable<long> payloads. File ID presence has a separate flag:
    // an all-zero or full-width 128-bit ID remains a valid identity.
    private readonly struct StoredNode(ScanNode node)
    {
        internal readonly string Name = node.Name;
        internal readonly FileIdentity Identity = node.Metadata.Identity.GetValueOrDefault();
        internal readonly long Default = node.Metadata.DefaultBytes ?? -1;
        internal readonly long Logical = node.Metadata.LogicalBytes ?? -1;
        internal readonly long Allocated = node.Metadata.AllocatedBytes ?? -1;
        internal readonly int Parent = node.Parent;
        internal readonly uint LinkCount = node.Metadata.LinkCount;
        internal readonly int StreamCount = node.Metadata.StreamCount;
        internal readonly EntryState State = node.Metadata.State;
        internal readonly int NativeError = node.Metadata.NativeError;
        internal readonly byte Flags = (byte)((node.IsDirectory ? 1 : 0) | (node.Metadata.Identity.HasValue ? 2 : 0));
        internal ScanNode Expand() => new(Name, Parent, (Flags & 1) != 0,
            new(Default < 0 ? null : Default, Logical < 0 ? null : Logical, Allocated < 0 ? null : Allocated,
                (Flags & 2) != 0 ? Identity : null, LinkCount, StreamCount, State, NativeError));
    }
    private readonly List<Block> blocks = [];
    private bool frozen;
    public int Count { get; private set; }
    public ScanNode this[int id] => At(id).Expand();
    private ref readonly StoredNode At(int id)
    {
        if ((uint)id >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(id));
        return ref blocks[id >> BlockShift].Items[id & BlockMask];
    }
    internal string Name(int id) => At(id).Name;
    internal int Parent(int id) => At(id).Parent;
    internal bool HasIdentity(int id) => (At(id).Flags & 2) != 0;
    internal FileIdentity Identity(int id) => At(id).Identity;
    internal void Add(ScanNode node)
    {
        if (frozen) throw new InvalidOperationException("Published nodes are immutable.");
        if ((Count & BlockMask) == 0) blocks.Add(new(new StoredNode[BlockSize]));
        Writable(Count >> BlockShift).Items[Count & BlockMask] = new(node); Count++;
    }
    internal void Update(int id, ScanNode node)
    {
        if (frozen) throw new InvalidOperationException("Published nodes are immutable.");
        if ((uint)id >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(id));
        Writable(id >> BlockShift).Items[id & BlockMask] = new(node);
    }
    private Block Writable(int index)
    {
        var block = blocks[index];
        if (block.Shared) blocks[index] = block = new((StoredNode[])block.Items.Clone());
        return block;
    }
    internal NodeStore SnapshotCopy()
    {
        var copy = new NodeStore { Count = Count };
        foreach (var block in blocks) { block.Shared = true; copy.blocks.Add(block); }
        return copy;
    }
    internal void Freeze() => frozen = true;
    public IEnumerator<ScanNode> GetEnumerator()
    { for (int i = 0; i < Count; i++) yield return this[i]; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
