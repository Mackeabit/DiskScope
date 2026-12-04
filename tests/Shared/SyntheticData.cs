using DiskScope.Core;

namespace DiskScope.TestSupport;

internal static class SyntheticData
{
    internal static ScanSnapshot Million()
    {
        var builder = new ScanBuilder();
        builder.Add(@"C:\synthetic", -1, true, new(0, 0, 0, new(1, 1, 0), 1, 0, EntryState.Complete));
        for (int d = 0; d < 1000; d++)
        {
            int parent = builder.Add($"folder-{d:D4}", 0, true, new(0, 0, 0, new(1, (ulong)(d + 2), 0), 1, 0, EntryState.Complete));
            for (int f = 0; f < 1000; f++)
            {
                long length = f % 10 == 0 ? 1048576 : 8192;
                builder.Add($"file-{f:D6}.bin", parent, false, new(length, length, length,
                    new(1, checked((ulong)(1002 + d * 1000 + f)), 0), 1, 1, EntryState.Complete));
            }
        }
        return builder.Publish(DateTimeOffset.Now);
    }
}
