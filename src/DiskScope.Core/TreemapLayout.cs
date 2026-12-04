namespace DiskScope.Core;

public readonly record struct TileWeight(int NodeId, long Bytes, int GroupCount = 1, bool OwnStreams = false);
public readonly record struct MapTile(TileWeight Item, double X, double Y, double Width, double Height)
{ public bool Contains(double x, double y) => x >= X && y >= Y && x < X + Width && y < Y + Height; }

public static class TreemapLayout
{
    // Disjoint immediate children only: descendants must never overlap an ancestor's weight.
    public static TileWeight[] Weights(ScanSnapshot snapshot, int folder, SizeMetric metric)
    {
        var result = new List<TileWeight>();
        foreach (int child in snapshot.Children(folder))
        {
            var t = snapshot.Totals(child);
            long bytes = metric == SizeMetric.Allocated ? t.AllocatedBytes : t.LogicalBytes;
            if (bytes > 0) result.Add(new(child, bytes));
        }
        long own = metric == SizeMetric.Allocated ? snapshot.OwnedAllocation(folder) : snapshot.Nodes[folder].Metadata.LogicalBytes ?? 0;
        if (own > 0) result.Add(new(folder, own, OwnStreams: true));
        result.Sort((a, b) => { int order = b.Bytes.CompareTo(a.Bytes); return order != 0 ? order : a.NodeId.CompareTo(b.NodeId); });
        return result.ToArray();
    }

    public static MapTile[] Create(IReadOnlyList<TileWeight> input, double width, double height, int maxTiles = 256)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 || maxTiles < 2) return [];
        long total = 0; foreach (var w in input) total = checked(total + w.Bytes);
        if (total <= 0) return [];
        var weights = new List<TileWeight>(); long grouped = 0; int groupCount = 0;
        foreach (var w in input)
        {
            if (w.Bytes <= 0) continue;
            if (weights.Count >= maxTiles - 1 || (double)w.Bytes / total * width * height < 24)
            { grouped = checked(grouped + w.Bytes); groupCount += w.GroupCount; }
            else weights.Add(w);
        }
        if (grouped > 0) weights.Add(new(-1, grouped, groupCount));
        var tiles = new List<MapTile>(weights.Count);
        void Partition(int start, int end, long sum, double x, double y, double w, double h)
        {
            if (end - start == 1) { tiles.Add(new(weights[start], x, y, w, h)); return; }
            int middle = start; long left = 0;
            do { left = checked(left + weights[middle++].Bytes); }
            while (middle < end - 1 && left < sum / 2);
            double ratio = (double)left / sum;
            if (w >= h)
            { double split = w * ratio; Partition(start, middle, left, x, y, split, h); Partition(middle, end, sum - left, x + split, y, w - split, h); }
            else
            { double split = h * ratio; Partition(start, middle, left, x, y, w, split); Partition(middle, end, sum - left, x, y + split, w, h - split); }
        }
        if (weights.Count > 0) Partition(0, weights.Count, total, 0, 0, width, height);
        return tiles.ToArray();
    }
}
