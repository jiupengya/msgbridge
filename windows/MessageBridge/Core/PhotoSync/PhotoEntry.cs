namespace MessageBridge.Core.PhotoSync;

/// <summary>
/// 一张已同步照片的指纹。mtime 截断到秒，避开 Windows 100ns 与 Android/文件系统精度差异。
/// </summary>
public sealed record PhotoEntry(string Path, long Size, long Mtime)
{
    public static long TruncateToSecond(long utcTicks)
        => utcTicks / TimeSpan.TicksPerSecond;
}
