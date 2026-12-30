using System.Net;
using System.Text;
using FutariNoHome.Core;

namespace FutariNoHome.Tests;

public class ApiTests
{
    private sealed class Stub(Func<HttpRequestMessage, string?, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++;
            return reply(r, r.Content is null ? null : await r.Content.ReadAsStringAsync(ct));
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static HttpResponseMessage Json(string s, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(s, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task 招待は部屋を指定しUserAgentとCookieを付けて送る()
    {
        HttpRequestMessage? sent = null; string? body = null;
        using var api = new VRChatApi("me@example.com", "secret", new Stub((r, b) => { (sent, body) = (r, b); return Json("{}"); }));
        await api.InviteAsync(T.B, Location.TryParse(T.Room(T.A))!);
        Assert.Equal($"https://api.vrchat.cloud/api/1/invite/{T.B}", sent!.RequestUri!.ToString());
        Assert.Equal("auth=secret", sent.Headers.GetValues("Cookie").Single());
        Assert.Matches(@"^FutariNoHome/\d+\.\d+\.\d+ me@example\.com$", string.Join(' ', sent.Headers.GetValues("User-Agent")));
        Assert.Contains(T.Room(T.A), body);
    }

    [Fact]
    public async Task 制限されたら指定の時間まで送らない()
    {
        var clock = new Clock();
        var stub = new Stub((_, _) =>
        {
            var r = Json("{}", HttpStatusCode.TooManyRequests);
            r.Headers.TryAddWithoutValidation("Retry-After", "60");
            return r;
        });
        using var api = new VRChatApi("me@example.com", "s", stub, clock);
        await Assert.ThrowsAsync<RateLimitedException>(() => api.RequestInviteAsync(T.B));
        clock.Now += TimeSpan.FromSeconds(59);
        await Assert.ThrowsAsync<RateLimitedException>(() => api.RequestInviteAsync(T.B));
        Assert.Equal(1, stub.Calls);
        clock.Now += TimeSpan.FromSeconds(2);
        await Assert.ThrowsAsync<RateLimitedException>(() => api.RequestInviteAsync(T.B));
        Assert.Equal(2, stub.Calls);
    }

    [Fact]
    public async Task ログイン切れは再試行しない()
    {
        var stub = new Stub((_, _) => Json("{}", HttpStatusCode.Unauthorized));
        using var api = new VRChatApi("me@example.com", "s", stub);
        await Assert.ThrowsAsync<SessionExpiredException>(() => api.IsInVRChatAsync(T.B));
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public async Task デバイスコードの承認でセッションを受け取る()
    {
        using var api = new VRChatApi("me@example.com", null, new Stub((_, _) =>
        {
            var r = Json("""{"user":{"id":"x"}}""");
            r.Headers.TryAddWithoutValidation("Set-Cookie", "auth=authcookie_1; Path=/; HttpOnly");
            return r;
        }));
        Assert.True(await api.WaitForLoginAsync(new("d", "u", "", "", 60, 5)));
        Assert.Equal("authcookie_1", api.Session);
    }

    [Theory]
    [InlineData("https://vrchat.com/device?code=1", true)]
    [InlineData("https://vrchat.com.evil.example/device", false)]
    [InlineData("http://vrchat.com/device", false)]
    [InlineData("file:///c:/x.exe", false)]
    public void 公式の承認ページだけを開く(string url, bool ok) =>
        Assert.Equal(ok, new DeviceCode("d", "u", url, url, 60, 5).SafeUrl is not null);

    [Theory]
    [InlineData("me@example.com", true)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("a\r\nX: y", false)]
    public void 連絡先を確かめる(string c, bool ok) => Assert.Equal(ok, VRChatApi.IsValidContact(c));
}

public class EngineTests
{
    private sealed class Launcher : IVRChatLauncher
    {
        public List<string> Log = [];
        public bool IsRunning { get; set; }
        public void Launch(Location? room) => Log.Add("launch " + room);
        public void OpenJoinScreen(Location room) => Log.Add("join " + room);
    }

    private sealed class Api : IVRChatApi
    {
        public List<string> Log = [];
        public bool Online = true;
        public Exception? Fail;
        public Task<bool> IsInVRChatAsync(string u, CancellationToken ct) => Fail is null ? Task.FromResult(Online) : Task.FromException<bool>(Fail);
        public Task RequestInviteAsync(string u, CancellationToken ct) { Log.Add("request " + u); return Task.CompletedTask; }
        public Task InviteAsync(string u, Location r, CancellationToken ct) { Log.Add($"invite {u} {r}"); return Task.CompletedTask; }
    }

    private static (HomeEngine, Launcher, Api) New()
    {
        var (l, a) = (new Launcher(), new Api());
        return (new HomeEngine(new HomeCoordinator(new(T.A, T.B, T.Home)), l, TimeProvider.System) { Api = a }, l, a);
    }

    [Fact]
    public async Task 相手が不在なら申し込まずに通常起動する()
    {
        var (e, l, a) = New();
        a.Online = false;
        await e.StartAsync();
        Assert.Empty(a.Log);
        Assert.Equal(["launch "], l.Log);
    }

    [Fact]
    public async Task 招待が届けばその部屋で起動する()
    {
        var (e, l, a) = New();
        await e.StartAsync();
        await e.HandleAsync(new Notice(NoticeKind.Invite, "n", T.B, T.Room(T.B), DateTimeOffset.UtcNow));
        Assert.Equal(["request " + T.B], a.Log);
        Assert.Equal(["launch " + T.Room(T.B)], l.Log);
    }

    [Fact]
    public async Task ログイン切れやログインなしでもVRChatは始められる()
    {
        var (e, l, a) = New();
        var expired = false;
        e.SessionExpired += () => expired = true;
        a.Fail = new SessionExpiredException();
        await e.StartAsync();
        Assert.True(expired);
        e.Api = null;
        await e.StartAsync();
        Assert.Equal(["launch ", "launch "], l.Log);
    }

    [Fact]
    public async Task 招待はペアの相手だけに送る()
    {
        var (e, l, a) = New();
        l.IsRunning = true;
        await e.HandleAsync(new RoomChange(T.Room(T.A), true));
        await e.HandleAsync(new Notice(NoticeKind.InviteRequest, "x", T.C, null, DateTimeOffset.UtcNow));
        await e.HandleAsync(new Notice(NoticeKind.InviteRequest, "y", T.B, null, DateTimeOffset.UtcNow));
        Assert.Equal([$"invite {T.B} {T.Room(T.A)}"], a.Log);
    }

    [Fact]
    public async Task 終了後に残った古いログの部屋へは招待しない()
    {
        var (e, _, a) = New();
        await e.HandleAsync(new RoomChange(T.Room(T.A), true));
        await e.HandleAsync(new Notice(NoticeKind.InviteRequest, "y", T.B, null, DateTimeOffset.UtcNow));
        Assert.Empty(a.Log);
    }
}
