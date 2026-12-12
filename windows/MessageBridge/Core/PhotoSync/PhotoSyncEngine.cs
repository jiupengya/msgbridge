using System.Text.Json.Nodes;

namespace MessageBridge.Core.PhotoSync;

/// <summary>
/// 电脑端同步引擎：扫描 → 算计划 → 逐张推给手机 → 删多余的 → 全部成功才写清单。
///
/// 文件内容走原始字节（<see cref="BridgeConnection.SendRaw"/>），不经过 JSON/base64，
/// 所以 493 MB 就是 493 MB，不多传 33%。
/// </summary>
public sealed class PhotoSyncEngine
{
    private readonly string _root;
    private readonly string _manifestPath;

    public PhotoSyncEngine(string root, string manifestPath)
    {
        _root = root;
        _manifestPath = manifestPath;
    }

    public string Root => _root;

    public event Action<string>? Log;

    /// <summary>(已完成, 总数, 当前文件)</summary>
    public event Action<int, int, string>? Progress;

    public SyncManifest LoadManifest() => SyncManifest.Load(_manifestPath);

    /// <summary>扫描电脑目录并算出这一轮要做什么。</summary>
    public SyncPlan ComputePlan(out Dictionary<string, PhotoEntry> current)
    {
        current = PhotoScanner.Scan(_root);
        var last = LoadManifest();
        var plan = SyncPlan.Build(current, last);

        Log?.Invoke(
            $"扫描 {current.Count} 张：新增 {plan.Adds.Count}，修改 {plan.Modifies.Count}，" +
            $"删除 {plan.Deletes.Count}，未变 {plan.Unchanged}");

        return plan;
    }

    /// <summary>执行一轮同步。全部成功才更新清单，中途失败保持旧清单以便下次续上。</summary>
    public async Task<bool> RunAsync(
        BridgeConnection conn,
        SyncPlan plan,
        Dictionary<string, PhotoEntry> current,
        CancellationToken ct = default)
    {
        if (plan.IsDeleteTooMassive())
        {
            Log?.Invoke("要删的比例过高，疑似目录异常（磁盘没挂载 / 权限问题），已中止");
            return false;
        }

        if (plan.IsEmpty)
        {
            Log?.Invoke("没有变化，跳过");
            return true;
        }

        // 1. 先把计划告诉手机
        var uploads = plan.Adds.Concat(plan.Modifies).ToList();
        var planBody = new JsonObject
        {
            ["uploads"] = new JsonArray(
                uploads.Select(c => (JsonNode)new JsonObject
                {
                    ["path"] = c.Path,
                    ["size"] = c.SizeToSend
                }).ToArray()),
            ["deletes"] = new JsonArray(
                plan.Deletes.Select(c => (JsonNode)JsonValue.Create(c.Path)!).ToArray()),
            ["total"] = current.Count
        };

        if (!conn.Send(Packet.Create(Packet.Types.FsPlan, planBody)))
        {
            Log?.Invoke("发送计划失败");
            return false;
        }

        // 2. 逐张上传（串行，简单可控）
        for (var i = 0; i < uploads.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var change = uploads[i];
            Progress?.Invoke(i, uploads.Count, change.Path);

            var ok = await Task.Run(() => SendFile(conn, change.Path, ct), ct)
                .ConfigureAwait(false);
            if (!ok)
            {
                Log?.Invoke($"传 {change.Path} 失败，本轮中止，清单保持旧版本");
                return false;
            }
        }

        // 3. 删除多余的
        foreach (var change in plan.Deletes)
        {
            ct.ThrowIfCancellationRequested();
            conn.Send(Packet.Create(Packet.Types.FsDelete,
                new JsonObject { ["path"] = change.Path }));
        }

        // 4. 收尾
        conn.Send(Packet.Create(Packet.Types.FsDone, new JsonObject
        {
            ["ok"] = true,
            ["total"] = current.Count
        }));

        // 5. 只有全部成功才写新清单
        SyncManifest.FromScan(current).Save(_manifestPath);
        Progress?.Invoke(uploads.Count, uploads.Count, "");
        Log?.Invoke("同步完成，清单已更新");
        return true;
    }

    private bool SendFile(BridgeConnection conn, string relPath, CancellationToken ct)
    {
        var full = Path.Combine(_root, relPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full))
        {
            Log?.Invoke($"文件不见了：{relPath}");
            return false;
        }

        var info = new FileInfo(full);
        var mtime = PhotoEntry.TruncateToSecond(info.LastWriteTimeUtc.Ticks);

        var header = Packet.Create(Packet.Types.FsPut, new JsonObject
        {
            ["path"] = relPath,
            ["size"] = info.Length,
            ["mtime"] = mtime
        });

        // 头和字节必须原子发送，否则中间的 pong 会把接收端带错位
        using var fs = File.OpenRead(full);
        return conn.SendFileFrame(header, fs, info.Length, ct);
    }
}
