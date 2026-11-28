using System.Text.Json;
using SeaMonkeys.Core.Models;

namespace SeaMonkeys.App;

public sealed class BattleHistoryEntry
{
    public DateTimeOffset StartTime { get; set; }
    public string MapName { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Server { get; set; } = string.Empty;
    public int PlayerCount { get; set; }
    public double AllyAvgWeighted { get; set; }
    public double EnemyAvgWeighted { get; set; }

    /// <summary>该局对应的回放文件路径，用于后续渲染可视化。</summary>
    public string ReplayPath { get; set; } = string.Empty;

    public List<BattleHistoryPlayer> Players { get; set; } = new();
}

public sealed class BattleHistoryPlayer
{
    public string Name { get; set; } = string.Empty;
    public string Clan { get; set; } = string.Empty;
    public string Ship { get; set; } = string.Empty;
    public string Relation { get; set; } = string.Empty;
    public string Component { get; set; } = string.Empty;
    public double Weighted { get; set; }
    public double Winrate { get; set; }
}

/// <summary>本地对局历史（JSON 列表，最多保留 N 条）。</summary>
public sealed class BattleHistoryRepository
{
    private const int MaxEntries = 200;

    // 注意:静态字段按声明顺序初始化,FilePath 必须先于 Current,
    // 否则 Current 构造时 FilePath 为 null,启动时不会加载历史。
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SeaMonkeys",
        "History.json");

    public static BattleHistoryRepository Current { get; } = new();

    private List<BattleHistoryEntry> entries = new();

    private BattleHistoryRepository() => Load();

    public IReadOnlyList<BattleHistoryEntry> Entries => entries;

    private void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                string json = File.ReadAllText(FilePath);
                entries = JsonSerializer.Deserialize<List<BattleHistoryEntry>>(json) ?? new();
            }
        }
        catch
        {
            AtomicFile.Backup(FilePath);
            entries = new();
        }
    }

    private void Save()
    {
        try
        {
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
        }
    }

    public void Add(BattleHistoryEntry entry)
    {
        // 同一开战时间视为同一局，去重。
        if (entry.StartTime != DateTimeOffset.MinValue)
        {
            entries.RemoveAll(e => e.StartTime == entry.StartTime);
        }
        entries.Insert(0, entry);
        if (entries.Count > MaxEntries)
        {
            entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
        }
        Save();
    }

    public void Clear()
    {
        entries.Clear();
        Save();
    }

    /// <summary>回查到真实回放后回填,避免下次再扫描目录。</summary>
    public void UpdateReplayPath(DateTimeOffset startTime, string replayPath)
    {
        if (startTime == DateTimeOffset.MinValue)
        {
            return;
        }

        foreach (BattleHistoryEntry entry in entries)
        {
            if (entry.StartTime == startTime && entry.ReplayPath != replayPath)
            {
                entry.ReplayPath = replayPath;
                Save();
                return;
            }
        }
    }
}
