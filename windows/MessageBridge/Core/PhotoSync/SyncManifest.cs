using System.Text.Json;

namespace MessageBridge.Core.PhotoSync;

/// <summary>
/// 上次同步完成后的清单。它的唯一作用是回答「手机里多出来的文件，是电脑删了，还是本来就不该管」。
/// 每次同步全部成功后才写新清单；中途失败则保留旧清单，下次还能接着比对。
/// </summary>
public sealed class SyncManifest
{
    private readonly Dictionary<string, PhotoEntry> _entries;

    public SyncManifest(Dictionary<string, PhotoEntry>? entries = null)
    {
        _entries = entries ?? new Dictionary<string, PhotoEntry>(StringComparer.Ordinal);
    }

    public int Count => _entries.Count;

    public IReadOnlyDictionary<string, PhotoEntry> Entries => _entries;

    public bool TryGet(string path, out PhotoEntry entry) => _entries.TryGetValue(path, out entry!);

    public static SyncManifest Load(string path)
    {
        if (!File.Exists(path))
            return new SyncManifest();

        var json = File.ReadAllText(path);
        var list = JsonSerializer.Deserialize<List<PhotoEntry>>(json) ?? [];

        var dict = new Dictionary<string, PhotoEntry>(StringComparer.Ordinal);
        foreach (var e in list)
            dict[e.Path] = e;

        return new SyncManifest(dict);
    }

    public static SyncManifest FromScan(Dictionary<string, PhotoEntry> scan) => new(scan);

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var list = _entries.Values.OrderBy(e => e.Path, StringComparer.Ordinal).ToList();
        var json = JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true });

        // 先写临时文件再替换，避免写一半断电留下坏清单
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }
}
