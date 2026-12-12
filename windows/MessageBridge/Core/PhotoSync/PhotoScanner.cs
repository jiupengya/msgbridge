namespace MessageBridge.Core.PhotoSync;

/// <summary>
/// 扫描电脑侧的固定照片目录，只挑 jpg / jpeg。
/// 键一律用相对路径，这样有没有子目录都不会错，也让手机端可以直接拼接写入路径。
/// </summary>
public static class PhotoScanner
{
    private static readonly string[] Extensions = [".jpg", ".jpeg"];

    public static Dictionary<string, PhotoEntry> Scan(string root)
    {
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"照片目录不存在: {root}");

        var result = new Dictionary<string, PhotoEntry>(StringComparer.Ordinal);

        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(IsPhoto);

        foreach (var full in files)
        {
            var info = new FileInfo(full);
            var rel = Path.GetRelativePath(root, full);

            // 相对路径统一用 / 分隔，方便手机端拼接
            rel = rel.Replace('\\', '/');

            result[rel] = new PhotoEntry(
                rel,
                info.Length,
                PhotoEntry.TruncateToSecond(info.LastWriteTimeUtc.Ticks));
        }

        return result;
    }

    private static bool IsPhoto(string path)
    {
        var ext = Path.GetExtension(path);
        return Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }
}
