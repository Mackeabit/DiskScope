using CommunityToolkit.Mvvm.ComponentModel;
using DiskScope.Core;

namespace DiskScope.App;

public partial class ExplorerViewModel : ObservableObject
{
    [ObservableProperty] public partial string Status { get; set; } = "폴더를 선택하고 스캔을 시작하세요.";
    [ObservableProperty] public partial string Logical { get; set; } = "—";
    [ObservableProperty] public partial string Allocated { get; set; } = "—";
    [ObservableProperty] public partial string Coverage { get; set; } = "대기";
    [ObservableProperty] public partial string Summary { get; set; } = "일반 권한 · 파일 내용은 읽지 않습니다.";
    [ObservableProperty] public partial string Volume { get; set; } = "드라이브의 전체 사용량과 스캔 합계는 다를 수 있습니다.";
    [ObservableProperty] public partial string CurrentPath { get; set; } = "스캔 결과가 여기에 표시됩니다.";
    [ObservableProperty] public partial string Selection { get; set; } = "목록이나 타일을 선택하면 상세 정보가 표시됩니다.";
    [ObservableProperty] public partial string Page { get; set; } = "0개";
    [ObservableProperty] public partial string ScanAction { get; set; } = "스캔 시작";
    [ObservableProperty] public partial string SnapshotNotice { get; set; } = "스캔한 시점의 결과를 표시합니다. 실시간 변경 감시는 하지 않습니다.";
    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial bool CanScan { get; set; } = true;
    [ObservableProperty] public partial bool HasResults { get; set; }
    // Determinate only for whole-drive scans, where the drive's used space is a fair goal.
    [ObservableProperty] public partial bool ProgressIndeterminate { get; set; }
    [ObservableProperty] public partial double ProgressValue { get; set; }
    [ObservableProperty] public partial string MapHint { get; set; } = "클릭해서 선택 · 더블클릭으로 폴더 열기 · 우클릭 메뉴";
}

public sealed class EntryRow
{
    public int Id { get; }
    public string Name { get; }
    public string FullPath { get; }
    public string Logical { get; }
    public string Allocated { get; }
    public string Note { get; }
    public string ShareText { get; }
    public Microsoft.UI.Xaml.GridLength ShareWidth { get; }
    public Microsoft.UI.Xaml.GridLength RestWidth { get; }
    public string AccessibleName => $"{Name}, 논리 {Logical}, 고유 할당 {Allocated}, 비율 {ShareText}, {Note}";
    public Microsoft.UI.Xaml.Visibility FolderIconVisibility { get; }
    public Microsoft.UI.Xaml.Visibility FileIconVisibility { get; }
    // baseBytes: the browsed folder's total in the chosen metric; the bar shows each row's share.
    public EntryRow(ScanSnapshot snapshot, int id, long baseBytes = 0, SizeMetric metric = SizeMetric.Allocated)
    {
        Id = id; var node = snapshot.Nodes[id]; var totals = snapshot.Totals(id);
        long bytes = metric == SizeMetric.Logical ? totals.LogicalBytes : totals.AllocatedBytes;
        double share = baseBytes > 0 ? Math.Clamp((double)bytes / baseBytes, 0, 1) : 0;
        ShareText = baseBytes <= 0 ? "—" : share >= 0.001 || bytes == 0 ? share.ToString("P1") : "<0.1%";
        ShareWidth = new(Math.Max(share, 0.0001), Microsoft.UI.Xaml.GridUnitType.Star);
        RestWidth = new(Math.Max(1 - share, 0.0001), Microsoft.UI.Xaml.GridUnitType.Star);
        Name = node.Name; FullPath = snapshot.PathOf(id);
        FolderIconVisibility = node.IsDirectory ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        FileIconVisibility = node.IsDirectory ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        Logical = DisplaySize.Known(totals.LogicalBytes, totals.UnknownLogical);
        Allocated = DisplaySize.Known(totals.AllocatedBytes, totals.UnknownAllocation);
        int owner = snapshot.AllocationOwner(id);
        Note = owner >= 0 && owner != id ? "하드링크 · 다른 이름에 귀속" :
            node.Metadata.LinkCount > 1 ? $"하드링크 {node.Metadata.LinkCount}개 · 공간 귀속" :
            totals.IssueCount > 0 ? $"미확인·제외 {totals.IssueCount:N0}개" :
            node.IsDirectory ? $"파일 {totals.FileCount:N0}개" : $"스트림 {node.Metadata.StreamCount}개";
    }
}

public sealed class DriveCard(VolumeReading volume)
{
    public string DriveRoot { get; } = volume.Root;
    public string Title { get; } = string.IsNullOrWhiteSpace(volume.Label) ? volume.Root : $"{volume.Label} ({volume.Root.TrimEnd(Path.DirectorySeparatorChar)})";
    public string FileSystem { get; } = string.IsNullOrEmpty(volume.FileSystem) ? "" : volume.FileSystem;
    public string Usage { get; } = volume.Used is { } used && volume.Capacity is { } total
        ? $"사용 {DisplaySize.Format(used)} / {DisplaySize.Format(total)} · 여유 {DisplaySize.Format(volume.Free ?? 0)}" : "용량 미확인";
    private double Share => volume.Used is { } used && volume.Capacity is > 0 and { } total ? Math.Clamp((double)used / total, 0, 1) : 0;
    public Microsoft.UI.Xaml.GridLength UsedWidth => new(Math.Max(Share, 0.0001), Microsoft.UI.Xaml.GridUnitType.Star);
    public Microsoft.UI.Xaml.GridLength FreeWidth => new(Math.Max(1 - Share, 0.0001), Microsoft.UI.Xaml.GridUnitType.Star);
    public string AccessibleName => $"{Title} 드라이브 스캔, {Usage}";
}

// One step of the path from the scanned root to the browsed folder.
public sealed record Crumb(int Id, string Name) { public override string ToString() => Name; }

public sealed class FolderRow(int id, string name, int depth, bool expanded)
{
    public int Id { get; } = id;
    public string Name { get; } = name;
    public string Toggle { get; } = expanded ? "\uE70D" : "\uE76C";
    public Microsoft.UI.Xaml.Thickness Indent { get; } = new(Math.Min(depth * 12, 72), 0, 0, 0);
}

public static class DisplaySize
{
    public static string Format(long value)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
        double size = Math.Abs((double)value); int unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return (value < 0 ? "−" : "") + size.ToString(unit == 0 ? "N0" : "N1") + " " + units[unit];
    }
    public static string Known(long value, int unknown) => unknown > 0
        ? value == 0 ? "미확인" : Format(value) + " + 미확인" : Format(value);
    public static string State(EntryState state)
    {
        if (state == EntryState.Complete) return "확인됨";
        var notes = new List<string>();
        if (state.HasFlag(EntryState.Denied)) notes.Add("접근 거부");
        if (state.HasFlag(EntryState.Missing)) notes.Add("사라짐");
        if (state.HasFlag(EntryState.Changed)) notes.Add("스캔 중 변경 감지");
        if (state.HasFlag(EntryState.ReparseSkipped)) notes.Add("재분석 지점 제외");
        if (state.HasFlag(EntryState.CloudSkipped)) notes.Add("클라우드·오프라인 제외");
        if (state.HasFlag(EntryState.IdentityUnknown)) notes.Add("파일 ID 미확인");
        if (state.HasFlag(EntryState.AllocationUnknown)) notes.Add("할당량 미확인");
        if (state.HasFlag(EntryState.StreamsUnknown)) notes.Add("스트림 미확인");
        if (state.HasFlag(EntryState.NotEnumerated)) notes.Add("폴더 열거 미완료");
        if (state.HasFlag(EntryState.Unsupported)) notes.Add("지원하지 않는 메타데이터");
        if (state.HasFlag(EntryState.IoError)) notes.Add("읽기 오류");
        return string.Join(" · ", notes);
    }
}
