using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace FutariNoHome.Core;

public enum NoticeKind { Invite, InviteRequest }

/// <param name="Location">招待先。まだ検証していない。</param>
public sealed record Notice(NoticeKind Kind, string Id, string SenderId, string? Location, DateTimeOffset CreatedAt);

/// <summary>VRChatの通知を受信専用のWebSocketで受け取る。定期的な問い合わせはしない。</summary>
public sealed class NotificationStream(string session, string userAgent)
{
    public event Action<Notice>? Received;
    public event Action<bool>? ConnectionChanged;

    /// <summary>切れたら間隔を広げながらつなぎ直す。セッションが無効なら例外で終わる。</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var failures = 0;
        while (true)
        {
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("User-Agent", userAgent);
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(30);
                // URLに秘密情報が入るため、例外の内容も含めて記録しない。
                await ws.ConnectAsync(new Uri("wss://pipeline.vrchat.cloud/?authToken=" + Uri.EscapeDataString(session)), ct);
                ConnectionChanged?.Invoke(true);
                await foreach (var text in ReadAsync(ws, ct))
                {
                    if (IsAuthError(text)) throw new SessionExpiredException();
                    failures = 0;
                    if (Parse(text) is { } notice) Received?.Invoke(notice);
                }
            }
            catch (Exception e) when (e is WebSocketException or IOException or HttpRequestException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            finally { ConnectionChanged?.Invoke(false); }
            ct.ThrowIfCancellationRequested();
            await Task.Delay(Backoff(failures++, Random.Shared.NextDouble()), ct);
        }
    }

    public static TimeSpan Backoff(int failures, double jitter) =>
        TimeSpan.FromSeconds(Math.Min(600, 5 * Math.Pow(2, Math.Min(failures, 10))) * (1 + jitter * 0.3));

    private static async IAsyncEnumerable<string> ReadAsync(WebSocket ws, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (ws.State == WebSocketState.Open)
        {
            var r = await ws.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close) yield break;
            message.Write(buffer, 0, r.Count);
            if (message.Length > 4 * 1024 * 1024) yield break;
            if (!r.EndOfMessage) continue;
            yield return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            message.SetLength(0);
        }
    }

    public static bool IsAuthError(string text)
    {
        using var d = TryParse(text);
        return d?.RootElement is { ValueKind: JsonValueKind.Object } e
            && e.TryGetProperty("err", out var err) && err.ValueKind == JsonValueKind.String
            && err.GetString()!.Contains("authToken", StringComparison.Ordinal);
    }

    public static Notice? Parse(string text)
    {
        using var outer = TryParse(text);
        if (outer is null || Text(outer.RootElement, "type") != "notification") return null;
        using var content = Nested(outer.RootElement, "content");
        if (content is null) return null;
        var n = content.RootElement;

        // 資料によって表記が違うため、両方を受け付ける。
        NoticeKind? kind = Text(n, "type") switch
        {
            "invite" => NoticeKind.Invite,
            "requestInvite" or "request-invite" => NoticeKind.InviteRequest,
            _ => null,
        };
        if (kind is null || Text(n, "id") is not { Length: > 0 } id || Text(n, "senderUserId") is not { } sender) return null;
        if (!DateTimeOffset.TryParse(Text(n, "created_at"), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var created)) return null;

        using var details = Nested(n, "details");
        return new(kind.Value, id, sender, details is null ? null : Text(details.RootElement, "worldId"), created);
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>オブジェクトと、文字列にしたJSONのどちらでも読む。</summary>
    private static JsonDocument? Nested(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return TryParse(v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText());
    }

    private static JsonDocument? TryParse(string s)
    {
        try { return JsonDocument.Parse(s); }
        catch (JsonException) { return null; }
    }
}
