using System.Collections.ObjectModel;

namespace DiskScope.Core;

public readonly record struct FileIdentity(ulong Volume, ulong Low, ulong High);

[Flags]
public enum EntryState
{
    Complete = 0, Denied = 1, Missing = 2, Changed = 4, ReparseSkipped = 8,
    CloudSkipped = 16, IdentityUnknown = 32, AllocationUnknown = 64,
    StreamsUnknown = 128, NotEnumerated = 256, Unsupported = 512, IoError = 1024
}

// LogicalBytes includes all observed $DATA streams. Null means unknown, never zero.
public readonly record struct FileMetadata(long? DefaultBytes, long? LogicalBytes, long? AllocatedBytes,
    FileIdentity? Identity, uint LinkCount, int StreamCount, EntryState State, int NativeError = 0);

public readonly record struct ScanNode(string Name, int Parent, bool IsDirectory, FileMetadata Metadata);
public readonly record struct NodeTotals(long LogicalBytes, long AllocatedBytes, int UnknownLogical,
    int UnknownAllocation, int IssueCount, int FileCount);
// AllocatedEstimate charges each hard-linked name allocation / link count, so it converges on
// unique allocation once every link was seen. It is a progress hint, not a published total.
public readonly record struct ScanProgress(int Entries, int Directories, string CurrentPath, TimeSpan Elapsed,
    long LogicalBytes = 0, long AllocatedEstimate = 0);
public sealed record VolumeReading(string Root, string FileSystem, long? Capacity, long? Free,
    DateTimeOffset MeasuredAt, int NativeError = 0, string Label = "")
{
    public long? Used => Capacity - Free;
}

public sealed class ScanSnapshot
{
    private readonly NodeStore nodes;
    private readonly NodeTotals[] totals;
    private readonly int[] owners, firstChild, nextSibling;
    public IReadOnlyList<ScanNode> Nodes { get; }
    public ReadOnlyCollection<int> Roots { get; }
    public DateTimeOffset Started { get; }
    public DateTimeOffset Finished { get; }
    public bool Cancelled { get; }
    public IReadOnlyList<VolumeReading> VolumesBefore { get; }
    public IReadOnlyList<VolumeReading> VolumesAfter { get; }
    public NodeTotals Total { get; }
    public int AliasCount { get; }

    internal ScanSnapshot(NodeStore nodes, NodeTotals[] totals, int[] owners, int[] roots,
        DateTimeOffset started, bool cancelled, VolumeReading[] before, VolumeReading[] after)
    {
        this.nodes = nodes; this.totals = totals; this.owners = owners;
        Nodes = nodes; Roots = Array.AsReadOnly(roots);
        Started = started; Finished = DateTimeOffset.Now; Cancelled = cancelled;
        VolumesBefore = Array.AsReadOnly(before); VolumesAfter = Array.AsReadOnly(after);
        firstChild = new int[nodes.Count]; nextSibling = new int[nodes.Count];
        Array.Fill(firstChild, -1); Array.Fill(nextSibling, -1);
        for (int i = nodes.Count - 1; i >= 0; i--)
        {
            int parent = nodes[i].Parent;
            if (parent >= 0) { nextSibling[i] = firstChild[parent]; firstChild[parent] = i; }
            if (owners[i] >= 0 && owners[i] != i) AliasCount++;
        }
        foreach (int root in roots) Total = Add(Total, totals[root]);
    }

    public NodeTotals Totals(int id) => totals[id];
    public int AllocationOwner(int id) => owners[id];
    public long OwnedAllocation(int id) => owners[id] == id ? nodes[id].Metadata.AllocatedBytes ?? 0 : 0;
    public IEnumerable<int> Children(int id)
    {
        for (int child = firstChild[id]; child >= 0; child = nextSibling[child]) yield return child;
    }
    public string PathOf(int id) => BuildPath(nodes, id);
    internal static string BuildPath(NodeStore nodes, int id)
    {
        var parts = new Stack<string>();
        while (id >= 0) { parts.Push(nodes.Name(id)); id = nodes.Parent(id); }
        return Path.Combine(parts.ToArray());
    }
    internal static NodeTotals Add(NodeTotals a, NodeTotals b) => new(
        checked(a.LogicalBytes + b.LogicalBytes), checked(a.AllocatedBytes + b.AllocatedBytes),
        checked(a.UnknownLogical + b.UnknownLogical), checked(a.UnknownAllocation + b.UnknownAllocation),
        checked(a.IssueCount + b.IssueCount), checked(a.FileCount + b.FileCount));
}
