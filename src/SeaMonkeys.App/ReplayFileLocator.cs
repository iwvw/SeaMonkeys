using SeaMonkeys.Core.Models;
using SeaMonkeys.Core.Parsing;

namespace SeaMonkeys.App;

/// <summary>
/// 把历史记录里的路径解析成真正可渲染的回放文件。
/// 对局观察期间保存的是 tempArenaInfo.json,回放文件要等对局结束后才会生成,
/// 因此需要按开战时间在 replays 目录里回查。
/// </summary>
public static class ReplayFileLocator
{
    /// <summary>路径是否为回放文件(而非对局元数据)。</summary>
    public static bool IsReplayFile(string? path)
        => !string.IsNullOrWhiteSpace(path)
            && (path.EndsWith(".wowsreplay", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".korablireplay", StringComparison.OrdinalIgnoreCase));

    /// <summary>返回可渲染的回放路径;找不到返回 null。</summary>
    public static string? Resolve(string replayPath, DateTimeOffset startTime, string? gamePath)
    {
        if (IsReplayFile(replayPath) && File.Exists(replayPath))
        {
            return replayPath;
        }

        if (string.IsNullOrWhiteSpace(gamePath) || startTime == DateTimeOffset.MinValue)
        {
            return null;
        }

        string directory = Path.Combine(gamePath, "replays");
        if (!Directory.Exists(directory))
        {
            return null;
        }

        // 回放文件在对局结束后写入,落在开战时间之后的一段窗口内。
        DateTime from = startTime.LocalDateTime.AddMinutes(-10);
        DateTime to = startTime.LocalDateTime.AddHours(2);
        var parser = new ArenaInfoParser();

        try
        {
            var candidates = Directory
                .EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
                .Where(IsReplayFile)
                .Select(path => new FileInfo(path))
                .Where(file => file.LastWriteTime >= from && file.LastWriteTime <= to)
                .OrderByDescending(file => file.LastWriteTime)
                .Take(20);

            foreach (FileInfo file in candidates)
            {
                try
                {
                    Battle battle = parser.Parse(file.FullName);
                    if (battle.StartTime == startTime)
                    {
                        return file.FullName;
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return null;
    }
}