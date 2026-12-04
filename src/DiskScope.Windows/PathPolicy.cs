namespace DiskScope.Windows;

public static class PathPolicy
{
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            (path[2] != '\\' && path[2] != '/')) throw new ArgumentException("로컬 드라이브의 절대 경로를 선택하세요.");
        if (path.AsSpan(2).Contains(':') || path.IndexOfAny(['*', '?', '"', '\0']) >= 0)
            throw new ArgumentException("파일 스트림이나 장치 경로는 스캔할 수 없습니다.");
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full)!;
        if (NativeMethods.GetDriveTypeW(root) == 4) throw new ArgumentException("네트워크 드라이브는 지원하지 않습니다.");
        return Path.TrimEndingDirectorySeparator(full);
    }

    public static string[] NormalizeRoots(IEnumerable<string> roots)
    {
        // Ordinal avoids collapsing distinct names in case-sensitive Windows directories.
        string Canonical(string path)
        {
            path = Normalize(path);
            try
            {
                using var handle = NativeMethods.Open(path);
                var buffer = new System.Text.StringBuilder(32768);
                uint length = NativeMethods.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
                if (length > 0 && length < buffer.Capacity) return Normalize(buffer.ToString());
            }
            catch (System.ComponentModel.Win32Exception) { } // Keep denied/missing roots for explicit coverage.
            return path;
        }
        string[] candidates = roots.Select(Canonical).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var selected = new List<string>();
        foreach (string path in candidates)
            if (!selected.Any(parent => path.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + "\\",
                StringComparison.Ordinal))) selected.Add(path);
        if (selected.Count == 0) throw new ArgumentException("스캔할 폴더가 없습니다.");
        return selected.ToArray();
    }
}
