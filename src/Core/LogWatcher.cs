using System.Text;
using System.Text.RegularExpressions;

namespace FutariNoHome.Core;

public enum LogEventKind { Joining, Entered, Left }

/// <param name="Location">入室先の文字列。まだ検証していない。</param>
public readonly record struct LogEvent(LogEventKind Kind, string? Location = null);

/// <summary>
/// VRChatのログの照合パターン。形式は非公式で、変わることがあるため、ここだけにまとめる。
/// </summary>
public static partial class LogPatterns
{
    private const string Head = @"\A\d{4}\.\d{2}\.\d{2} \d{2}:\d{2}:\d{2} \S+\s+-\s+\[Behaviour\] ";

    [GeneratedRegex(Head + @"Joining (?<loc>wrld_\S+)\s*\z")] public static partial Regex Joining();
    [GeneratedRegex(Head + @"Finished entering world\.?\s*\z")] public static partial Regex Entered();
    [GeneratedRegex(Head + @"OnLeftRoom\s*\z")] public static partial Regex Left();

    public static LogEvent? Parse(string line)
    {
        if (Joining().Match(line) is { Success: true } m) return new(LogEventKind.Joining, m.Groups["loc"].Value);
        if (Entered().IsMatch(line)) return new(LogEventKind.Entered);
        if (Left().IsMatch(line)) return new(LogEventKind.Left);
        return null;
    }
}

/// <param name="Location">今いる部屋。退室中はnull。</param>
/// <param name="IsReplay">アプリの起動前に書かれたログから復元した場合はtrue。</param>
public readonly record struct RoomChange(string? Location, bool IsReplay);

/// <summary>最新のログを読み取り専用で追いかけ、入室と退室を返す。</summary>
public sealed class LogWatcher(string directory)
{
    private string? _path;
    private long _position;
    private readonly List<byte> _partial = [];
    private string? _joining;
    private bool _first = true;

    /// <summary>新しく書かれた分を読む。約1秒ごとに呼ぶ。</summary>
    public IReadOnlyList<RoomChange> Poll()
    {
        var changes = new List<RoomChange>();
        var newest = new DirectoryInfo(directory) is { Exists: true } dir
            ? dir.EnumerateFiles("output_log_*.txt").OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name).FirstOrDefault()?.FullName
            : null;
        var replay = _first;

        if (newest is not null && newest != _path)
        {
            if (_path is not null)
            {
                if (File.Exists(_path)) Read(changes, false);
                changes.Add(new(null, false));
            }
            (_path, _position, _joining) = (newest, 0, null);
            _partial.Clear();
        }
        if (_path is not null && File.Exists(_path)) Read(changes, replay);
        _first = false;

        // 復元では途中の経過は要らない。最後の状態だけを返す。
        return replay && changes.Count > 1 ? [changes[^1]] : changes;
    }

    private void Read(List<RoomChange> changes, bool replay)
    {
        using var s = new FileStream(_path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (s.Length < _position) { _position = 0; _partial.Clear(); _joining = null; }
        s.Position = _position;
        var buffer = new byte[64 * 1024];
        int n;
        while ((n = s.Read(buffer)) > 0)
        {
            _position += n;
            var rest = buffer.AsSpan(0, n);
            int nl;
            while ((nl = rest.IndexOf((byte)'\n')) >= 0)
            {
                _partial.AddRange(rest[..nl]);
                rest = rest[(nl + 1)..];
                Handle(Encoding.UTF8.GetString(_partial.ToArray()).TrimEnd('\r'), changes, replay);
                _partial.Clear();
            }
            _partial.AddRange(rest); // 書きかけの行は、改行が来るまで待つ。
        }
    }

    private void Handle(string line, List<RoomChange> changes, bool replay)
    {
        if (LogPatterns.Parse(line) is not { } e) return;
        switch (e.Kind)
        {
            case LogEventKind.Joining:
                _joining = e.Location;
                break;
            // ワールドが偽の完了行を出せるので、直前のJoiningと組になったものだけを使う。
            case LogEventKind.Entered when _joining is not null:
                changes.Add(new(_joining, replay));
                _joining = null;
                break;
            case LogEventKind.Left:
                _joining = null;
                changes.Add(new(null, replay));
                break;
        }
    }
}
