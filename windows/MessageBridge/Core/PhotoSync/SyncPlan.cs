namespace MessageBridge.Core.PhotoSync;

public enum ChangeKind { Add, Modify, Delete }

public sealed record Change(ChangeKind Kind, string Path, long SizeToSend);

/// <summary>
/// 同步计划：把「电脑实际目录」和「上次清单」比出来的差集。
/// 电脑是唯一事实源，所以这里只算「要往手机做什么」，不考虑手机端反向改动。
/// </summary>
public sealed class SyncPlan
{
    public required List<Change> Adds { get; init; }
    public required List<Change> Modifies { get; init; }
    public required List<Change> Deletes { get; init; }
    public required int Unchanged { get; init; }
    public required int Total { get; init; }

    public int UploadCount => Adds.Count + Modifies.Count;
    public long UploadBytes => Adds.Sum(c => c.SizeToSend) + Modifies.Sum(c => c.SizeToSend);

    /// <summary>
    /// 判断增删改。三条公式：
    ///   新增 = 电脑有、清单没有
    ///   删除 = 清单有、电脑没有
    ///   修改 = 都有、但 size 或 mtime 变了
    /// </summary>
    public static SyncPlan Build(
        Dictionary<string, PhotoEntry> current,
        SyncManifest last)
    {
        var adds = new List<Change>();
        var modifies = new List<Change>();
        var deletes = new List<Change>();
        var unchanged = 0;

        foreach (var (path, cur) in current)
        {
            if (!last.TryGet(path, out var old))
            {
                adds.Add(new Change(ChangeKind.Add, path, cur.Size));
                continue;
            }

            if (cur.Size != old.Size || cur.Mtime != old.Mtime)
                modifies.Add(new Change(ChangeKind.Modify, path, cur.Size));
            else
                unchanged++;
        }

        foreach (var (path, old) in last.Entries)
        {
            if (!current.ContainsKey(path))
                deletes.Add(new Change(ChangeKind.Delete, path, 0));
        }

        return new SyncPlan
        {
            Adds = adds.OrderBy(c => c.Path, StringComparer.Ordinal).ToList(),
            Modifies = modifies.OrderBy(c => c.Path, StringComparer.Ordinal).ToList(),
            Deletes = deletes.OrderBy(c => c.Path, StringComparer.Ordinal).ToList(),
            Unchanged = unchanged,
            Total = current.Count,
        };
    }

    /// <summary>
    /// 安全阀：这次要删的比例太高的，几乎一定是扫描出问题了（磁盘没挂载 / 权限异常），
    /// 而不是你真的删了那么多。宁可中止也不误删手机上的照片。
    /// </summary>
    public bool IsDeleteTooMassive(int minManifestCount = 10, double ratio = 0.9)
    {
        if (Deletes.Count == 0) return false;

        var manifestTotal = Deletes.Count + Unchanged + Modifies.Count;
        if (manifestTotal < minManifestCount) return false;

        return Deletes.Count > manifestTotal * ratio;
    }

    public bool IsEmpty => UploadCount == 0 && Deletes.Count == 0;
}
