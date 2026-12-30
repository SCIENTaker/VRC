using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FutariNoHome.Core;

public interface IVRChatApi
{
    /// <summary>相手がVRChatの中にいるか。</summary>
    Task<bool> IsInVRChatAsync(string userId, CancellationToken ct = default);
    Task RequestInviteAsync(string userId, CancellationToken ct = default);
    Task InviteAsync(string userId, Location room, CancellationToken ct = default);
}

public class VRChatApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}
public sealed class SessionExpiredException() : VRChatApiException("VRChatへのログインが切れました。もう一度ログインしてください。");
public sealed class RateLimitedException(TimeSpan wait)
    : VRChatApiException($"VRChatへの連絡が混み合っています。約{Math.Ceiling(wait.TotalSeconds)}秒後にもう一度試してください。");

public sealed record DeviceCode(
    [property: JsonPropertyName("deviceCode")] string Code,
    [property: JsonPropertyName("userCode")] string UserCode,
    [property: JsonPropertyName("verificationUrl")] string VerificationUrl,
    [property: JsonPropertyName("verificationUrlComplete")] string VerificationUrlComplete,
    [property: JsonPropertyName("expiresIn")] int ExpiresIn,
    [property: JsonPropertyName("interval")] int Interval)
{
    /// <summary>ブラウザで開いてよい、VRChat公式の承認ページ。それ以外ならnull。</summary>
    public Uri? SafeUrl => new[] { VerificationUrlComplete, VerificationUrl }
        .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var x) ? x : null)
        .FirstOrDefault(u => u is { Scheme: "https", IsDefaultPort: true, UserInfo: "" }
            && (u.Host == "vrchat.com" || u.Host.EndsWith(".vrchat.com", StringComparison.Ordinal)));
}

public sealed record CurrentUser(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("displayName")] string? DisplayName);

/// <summary>
/// VRChatの非公式API。必要なときだけ呼び、自動での再試行はしない。
/// パスワードは扱わず、VRChatのサイト上で承認するデバイスコードでログインする。
/// </summary>
public sealed class VRChatApi : IVRChatApi, IDisposable
{
    private static readonly Uri Base = new("https://api.vrchat.cloud/api/1/");
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private DateTimeOffset _blockedUntil = DateTimeOffset.MinValue;
    private int _limited;

    public string UserAgent { get; }
    /// <summary>セッションを示すCookieの値。秘密情報なので、表示も記録もしない。</summary>
    public string? Session { get; private set; }

    public VRChatApi(string contact, string? session, HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        UserAgent = BuildUserAgent(contact);
        Session = session;
        _time = time ?? TimeProvider.System;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            BaseAddress = Base,
            Timeout = TimeSpan.FromSeconds(8),
        };
    }

    public static bool IsValidContact(string? c) =>
        c is { Length: >= 3 and <= 100 } && c.All(ch => ch is > ' ' and < (char)127 and not ('(' or ')'));

    private static string BuildUserAgent(string contact) => IsValidContact(contact)
        ? $"FutariNoHome/{typeof(VRChatApi).Assembly.GetName().Version?.ToString(3)} {contact}"
        : throw new ArgumentException("連絡先には、メールアドレスかURLを半角で入力してください。");

    public Task<DeviceCode> BeginLoginAsync(CancellationToken ct = default) =>
        SendAsync<DeviceCode>(HttpMethod.Post, "auth/device/code", null, ct);

    /// <summary>利用者がVRChatのサイトで承認するまで待つ。期限が切れたらfalse。</summary>
    public async Task<bool> WaitForLoginAsync(DeviceCode code, CancellationToken ct = default)
    {
        var deadline = _time.GetUtcNow() + TimeSpan.FromSeconds(Math.Clamp(code.ExpiresIn, 30, 1800));
        var interval = TimeSpan.FromSeconds(Math.Clamp(code.Interval, 5, 60));
        while (_time.GetUtcNow() < deadline)
        {
            await Task.Delay(interval, _time, ct);
            var status = await SendAsync<JsonElement>(HttpMethod.Post, "auth/device/status", new { deviceCode = code.Code }, ct);
            if (status.ValueKind == JsonValueKind.Object && status.TryGetProperty("user", out _))
                return Session is not null ? true : throw new VRChatApiException("ログインの情報を受け取れませんでした。");
        }
        return false;
    }

    public Task<CurrentUser> GetCurrentUserAsync(CancellationToken ct = default) =>
        SendAsync<CurrentUser>(HttpMethod.Get, "auth/user", null, ct);

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try { await SendAsync<JsonElement>(HttpMethod.Put, "logout", null, ct); }
        finally { Session = null; }
    }

    public async Task<bool> IsInVRChatAsync(string userId, CancellationToken ct = default)
    {
        var user = await SendAsync<JsonElement>(HttpMethod.Get, "users/" + Uri.EscapeDataString(userId), null, ct);
        return user.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.String && s.GetString() == "online";
    }

    public Task RequestInviteAsync(string userId, CancellationToken ct = default) =>
        SendAsync<JsonElement>(HttpMethod.Post, "requestInvite/" + Uri.EscapeDataString(userId), new { }, ct);

    public async Task InviteAsync(string userId, Location room, CancellationToken ct = default)
    {
        var path = "invite/" + Uri.EscapeDataString(userId);
        try { await SendAsync<JsonElement>(HttpMethod.Post, path, new { instanceId = room.ToString() }, ct); }
        catch (VRChatApiException e) when (e.Status == HttpStatusCode.BadRequest)
        {
            // 非公式の資料の例にはワールドIDを含まない形もあるため、形式エラーのときだけ1回試す。
            await SendAsync<JsonElement>(HttpMethod.Post, path, new { instanceId = room.InstanceId }, ct);
        }
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (now < _blockedUntil) throw new RateLimitedException(_blockedUntil - now);

        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (Session is not null) request.Headers.TryAddWithoutValidation("Cookie", "auth=" + Session);
        if (body is not null) request.Content = JsonContent.Create(body);

        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, ct); }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new VRChatApiException("VRChatに接続できませんでした。");
        }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                var wait = retry?.Delta ?? (retry?.Date - _time.GetUtcNow())
                    ?? TimeSpan.FromSeconds(Math.Min(3600, 30 * Math.Pow(2, _limited)));
                if (wait < TimeSpan.FromSeconds(1)) wait = TimeSpan.FromSeconds(1);
                _limited = Math.Min(_limited + 1, 10);
                _blockedUntil = _time.GetUtcNow() + wait;
                throw new RateLimitedException(wait);
            }
            _limited = 0;
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpiredException();
            if (!response.IsSuccessStatusCode)
                throw new VRChatApiException($"VRChatが要求を受け付けませんでした(エラー {(int)response.StatusCode})。", response.StatusCode);
            TakeSession(response);
            try
            {
                return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new JsonException();
            }
            catch (JsonException)
            {
                throw new VRChatApiException("VRChatの応答を読み取れませんでした。仕様が変わった可能性があります。");
            }
        }
    }

    private void TakeSession(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies)) return;
        foreach (var c in cookies)
        {
            var pair = c.Split(';', 2)[0].Trim();
            if (pair.StartsWith("auth=", StringComparison.Ordinal) && pair.Length > 5) Session = pair[5..];
        }
    }

    public void Dispose() => _http.Dispose();
}
