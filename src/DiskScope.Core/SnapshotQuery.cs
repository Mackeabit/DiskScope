namespace DiskScope.Core;

public enum QueryScope { Folder, LargestFiles, LargestFolders, Issues }
public enum SizeMetric { Allocated, Logical }

public static class SnapshotQuery
{
    public static int[] Find(ScanSnapshot snapshot, int folder, QueryScope scope, string search = "",
        string extension = "", SizeMetric metric = SizeMetric.Allocated, CancellationToken token = default)
    {
        search = search.Trim(); extension = extension.Trim();
        if (extension.Length > 0 && !extension.StartsWith('.')) extension = "." + extension;
        IEnumerable<int> candidates = scope == QueryScope.Folder && search.Length == 0 && extension.Length == 0
            ? snapshot.Children(folder) : Enumerable.Range(0, snapshot.Nodes.Count);
        // A parent index enables a bounded, linear descendant filter without building full paths.
        bool[]? inFolder = null;
        if (scope == QueryScope.Folder && (search.Length > 0 || extension.Length > 0))
        {
            inFolder = new bool[snapshot.Nodes.Count]; inFolder[folder] = true;
            for (int i = folder + 1; i < inFolder.Length; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                int parent = snapshot.Nodes[i].Parent;
                inFolder[i] = parent >= 0 && inFolder[parent];
            }
        }
        var result = new List<int>(); int inspected = 0;
        foreach (int id in candidates)
        {
            if ((inspected++ & 1023) == 0) token.ThrowIfCancellationRequested();
            var n = snapshot.Nodes[id];
            if (inFolder is not null && (id == folder || !inFolder[id])) continue;
            if (scope == QueryScope.LargestFiles && n.IsDirectory) continue;
            if (scope == QueryScope.LargestFolders && (!n.IsDirectory || n.Parent < 0)) continue;
            if (scope == QueryScope.Issues && n.Metadata.State == EntryState.Complete && snapshot.AllocationOwner(id) >= 0) continue;
            if (!n.Name.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
            if (extension.Length > 0 && (n.IsDirectory || !Path.GetExtension(n.Name).Equals(extension, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(id);
        }
        token.ThrowIfCancellationRequested();
        int Compare(int a, int b)
        {
            var x = snapshot.Totals(a); var y = snapshot.Totals(b);
            int order = (metric == SizeMetric.Allocated ? y.AllocatedBytes.CompareTo(x.AllocatedBytes) : y.LogicalBytes.CompareTo(x.LogicalBytes));
            if (order == 0) order = string.CompareOrdinal(snapshot.Nodes[a].Name, snapshot.Nodes[b].Name);
            return order != 0 ? order : a.CompareTo(b);
        }
        result.Sort(Compare); token.ThrowIfCancellationRequested();
        return result.ToArray();
    }
}
