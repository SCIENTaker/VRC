using System.Text;
using FutariNoHome.Core;

namespace FutariNoHome.Tests;

internal static class T
{
    public const string A = "usr_aaaaaaaa-0000-0000-0000-000000000000";
    public const string B = "usr_bbbbbbbb-0000-0000-0000-000000000000";
    public const string C = "usr_cccccccc-0000-0000-0000-000000000000";
    public const string Home = "wrld_11111111-0000-0000-0000-000000000000";
    public const string Other = "wrld_22222222-0000-0000-0000-000000000000";
    public static string Room(string owner, int n = 1, string world = Home) => $"{world}:{n}~private({owner})~region(jp)";
}

public class LocationTests
{
    [Fact]
    public void Invite部屋を元の形に戻せる()
    {
        var raw = $"{T.Home}:12345~private({T.A})~region(jp)~nonce(abc-1)";
        var l = Location.TryParse(raw)!;
        Assert.Equal(raw, l.ToString());
        Assert.Equal(T.A, l.OwnerId);
        Assert.True(l.IsSameRoom(Location.TryParse($"{T.Home}:12345~private({T.A})")));
    }

    [Theory]
    [InlineData("~private(" + T.A + ")~canRequestInvite~region(jp)")]
    [InlineData("~friends(" + T.A + ")~region(jp)")]
    [InlineData("~hidden(" + T.A + ")~region(jp)")]
    [InlineData("~region(jp)")]
    [InlineData("")]
    [InlineData("~private(" + T.A + ")~private(" + T.B + ")")]
    [InlineData("~private(" + T.A + ")~region(jp)&x=1")]
    [InlineData("~private(" + T.A + ")~region(jp)\" --evil")]
    [InlineData("~private(" + T.A + ")~region(jp)\n")]
    [InlineData("~private(x)")]
    [InlineData("~private(" + T.A + ")~unknown(1)")]
    public void Invite以外と不正な文字列を拒否する(string tail) => Assert.Null(Location.TryParse($"{T.Home}:1{tail}"));

    [Fact]
    public void URLからIDを取り出す()
    {
        Assert.Equal(T.Home, Ids.FindWorld($"https://vrchat.com/home/world/{T.Home}/info"));
        Assert.Equal(T.A, Ids.FindUser($"https://vrchat.com/home/user/{T.A}"));
        Assert.Equal("8JoV9XEdpo", Ids.FindUser("https://vrchat.com/home/user/8JoV9XEdpo"));
        Assert.Null(Ids.FindUser("https://vrchat.com/home"));
    }
}

public sealed class LogWatcherTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private const string P = "2026.12.30 12:00:00 Debug      -  ";
    public void Dispose() => Directory.Delete(_dir, true);

    private void Append(string file, string text, int age = 0)
    {
        var path = Path.Combine(_dir, file);
        File.AppendAllText(path, text, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-age));
    }

    private static string Enter(string loc) => $"{P}[Behaviour] Joining {loc}\r\n{P}[Behaviour] Finished entering world.\r\n";

    [Fact]
    public void 書きかけの行は改行まで待つ()
    {
        var w = new LogWatcher(_dir);
        Assert.Empty(w.Poll());
        var text = Enter(T.Room(T.A));
        Append("output_log_1.txt", text[..^5]);
        Assert.Empty(w.Poll());
        Append("output_log_1.txt", text[^5..]);
        Assert.Equal([new RoomChange(T.Room(T.A), false)], w.Poll());
        Assert.Empty(w.Poll());
    }

    [Fact]
    public void 起動前のログは最後の状態だけを復元する()
    {
        Append("output_log_1.txt", Enter(T.Room(T.A)) + $"{P}[Behaviour] OnLeftRoom\n" + Enter(T.Room(T.B)));
        Assert.Equal([new RoomChange(T.Room(T.B), true)], new LogWatcher(_dir).Poll());
    }

    [Fact]
    public void 新しいファイルに切り替え退室を伝える()
    {
        Append("output_log_1.txt", Enter(T.Room(T.A)), 5);
        var w = new LogWatcher(_dir);
        w.Poll();
        Append("output_log_2.txt", Enter(T.Room(T.B)));
        Assert.Equal([new RoomChange(null, false), new RoomChange(T.Room(T.B), false)], w.Poll());
    }

    [Fact]
    public void ワールドが出す偽の行を無視する()
    {
        var w = new LogWatcher(_dir);
        w.Poll();
        Append("output_log_1.txt", $"{P}[Behaviour] Finished entering world.\n{P}say [Behaviour] Joining {T.Room(T.A)}\n{P}[Behaviour] Finished entering world.\n");
        Assert.Empty(w.Poll());
    }

    [Fact]
    public void 書き込み中のファイルも読める()
    {
        using var s = new FileStream(Path.Combine(_dir, "output_log_1.txt"), FileMode.Create, FileAccess.Write, FileShare.Read);
        s.Write(Encoding.UTF8.GetBytes(Enter(T.Room(T.A))));
        s.Flush();
        Assert.Single(new LogWatcher(_dir).Poll());
    }
}

public class NotificationTests
{
    private static string Wrap(string type, string details, bool asString) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            type = "notification",
            content = asString ? (object)Body(type, details) : System.Text.Json.JsonDocument.Parse(Body(type, details)).RootElement,
        });

    private static string Body(string type, string details) =>
        $$"""{"id":"not_1","type":"{{type}}","senderUserId":"{{T.A}}","created_at":"2026-12-30T00:00:00.000Z","details":{{details}}}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 招待を二重の文字列でもオブジェクトでも読む(bool asString)
    {
        var n = NotificationStream.Parse(Wrap("invite", $$"""{"worldId":"{{T.Room(T.A)}}"}""", asString))!;
        Assert.Equal((NoticeKind.Invite, T.A, T.Room(T.A)), (n.Kind, n.SenderId, n.Location));
    }

    [Theory]
    [InlineData("requestInvite")]
    [InlineData("request-invite")]
    public void 招待リクエストを読む(string type) =>
        Assert.Equal(NoticeKind.InviteRequest, NotificationStream.Parse(Wrap(type, "\"{}\"", true))!.Kind);

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"type":"friend-online","content":"{}"}""")]
    [InlineData("""{"type":"notification","content":"x"}""")]
    [InlineData("""{"type":"notification"}""")]
    public void 関係のない通知で落ちない(string text) => Assert.Null(NotificationStream.Parse(text));

    [Fact]
    public void 無効なセッションを見分ける()
    {
        Assert.True(NotificationStream.IsAuthError("""{"err":"authToken doesn't correspond with an active session","authToken":"x"}"""));
        Assert.False(NotificationStream.IsAuthError("""{"type":"notification"}"""));
    }

    [Fact]
    public void 再接続の間隔は広がり上限がある()
    {
        Assert.Equal(5, NotificationStream.Backoff(0, 0).TotalSeconds);
        Assert.Equal(20, NotificationStream.Backoff(2, 0).TotalSeconds);
        Assert.Equal(600, NotificationStream.Backoff(99, 0).TotalSeconds);
    }
}
