namespace FutariNoHome.Core;

public sealed record HomeSettings(string MyId, string PartnerId, string HomeWorldId)
{
    /// <summary>「今は共有しない」がオフならtrue。</summary>
    public bool Sharing { get; init; } = true;
    /// <summary>「ホームに帰る」の後に、参加画面を自動で開くか。</summary>
    public bool AutoOpen { get; init; } = true;
}

/// <summary>調整役が、外側に実行を頼む動作。</summary>
public abstract record HomeAction
{
    /// <summary>相手がVRChatにいれば、招待をリクエストする。結果はPartnerUnavailableなどで返す。</summary>
    public sealed record RequestInvite : HomeAction;
    /// <summary>ペアの相手へ招待を送る。宛先は常に設定した相手。</summary>
    public sealed record SendInvite(Location Room) : HomeAction;
    /// <summary>VRChatを起動する。Roomがnullなら通常起動。</summary>
    public sealed record Launch(Location? Room) : HomeAction;
    /// <summary>起動中のVRChatに参加画面を開く。</summary>
    public sealed record OpenJoinScreen(Location Room) : HomeAction;
    public sealed record Notify(string Message) : HomeAction;
}

/// <summary>
/// 合流の判断だけを行う。時刻は引数で受け取り、通信もファイルの読み書きも行わない。
/// </summary>
public sealed class HomeCoordinator(HomeSettings settings)
{
    public static readonly TimeSpan LaunchWait = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan InGameWait = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan HostGrace = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan InviteInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MessageLifetime = TimeSpan.FromSeconds(60);

    private enum Purpose { Launch, Arrival, Button }
    private sealed record Pending(Purpose Purpose, DateTimeOffset At);

    private readonly HashSet<string> _seen = [];
    private Pending? _pending;
    private DateTimeOffset? _deferred;
    private DateTimeOffset _lastInvite = DateTimeOffset.MinValue;
    private Location? _lastShared;

    public HomeSettings Settings { get; private set; } = settings;
    /// <summary>今いる共有ルーム。別の場所にいるときはnull。</summary>
    public Location? CurrentRoom { get; private set; }
    public bool IsWaiting => _pending is not null;

    /// <summary>両者が同時に帰ったときは、IDが小さい側の部屋に集まる。</summary>
    private bool IsPreferredHost => string.CompareOrdinal(Settings.MyId, Settings.PartnerId) < 0;

    public IReadOnlyList<HomeAction> UpdateSettings(HomeSettings next)
    {
        Settings = next;
        if (!next.Sharing) ClearPending();
        if (CurrentRoom is not null && !IsShared(CurrentRoom)) CurrentRoom = null;
        return [];
    }

    /// <summary>「共有ホームで始める」「共有ホームに帰る」が押された。</summary>
    public IReadOnlyList<HomeAction> ButtonPressed(bool vrchatRunning, DateTimeOffset now)
    {
        if (!vrchatRunning)
        {
            if (!Settings.Sharing) return [new HomeAction.Launch(null)];
            if (_pending?.Purpose == Purpose.Launch) return [];
            _pending = new(Purpose.Launch, now);
            return [new HomeAction.Notify("相手の部屋に入れるか確認しています…"), new HomeAction.RequestInvite()];
        }
        if (!Settings.Sharing) return [new HomeAction.Notify("「今は共有しない」がオンです。オフにしてから、もう一度押してください。")];
        _pending = new(Purpose.Button, now);
        return [new HomeAction.Notify("相手に入室を申し込んでいます…"), new HomeAction.RequestInvite()];
    }

    /// <summary>ログから入室または退室を検知した。</summary>
    public IReadOnlyList<HomeAction> RoomChanged(string? rawLocation, bool isReplay, DateTimeOffset now)
    {
        var room = Location.TryParse(rawLocation);
        if (room is null || !IsShared(room))
        {
            CurrentRoom = null;
            if (rawLocation is not null) ClearPending();
            return [];
        }

        var known = room.IsSameRoom(_lastShared);
        CurrentRoom = _lastShared = room;
        if (room.OwnerId != Settings.MyId) { ClearPending(); return []; } // 合流できた。
        if (isReplay || known || !Settings.Sharing) return [];

        _pending = new(Purpose.Arrival, now);
        return [new HomeAction.RequestInvite()];
    }

    public IReadOnlyList<HomeAction> VRChatExited()
    {
        CurrentRoom = null;
        ClearPending();
        return [];
    }

    /// <summary>相手から招待が届いた。</summary>
    public IReadOnlyList<HomeAction> InviteReceived(string id, string senderId, string? rawLocation, DateTimeOffset createdAt, DateTimeOffset now)
    {
        if (!Accept(id, senderId, createdAt, now) || _pending is not { } p) return [];
        if (Location.TryParse(rawLocation) is not { } room || !IsShared(room) || room.IsSameRoom(CurrentRoom)) return [];
        if (now - p.At > (p.Purpose == Purpose.Launch ? LaunchWait : InGameWait)) return [];
        // 帰宅した後に別のワールドへ移っていたら、邪魔をしない。
        if (p.Purpose == Purpose.Arrival && CurrentRoom is null) return [];

        ClearPending();
        return p.Purpose switch
        {
            Purpose.Launch => [new HomeAction.Notify("相手の部屋で起動します。"), new HomeAction.Launch(room)],
            Purpose.Arrival when !Settings.AutoOpen =>
                [new HomeAction.Notify("相手がホームにいます。VRChat内の招待通知から参加できます。")],
            _ => [new HomeAction.Notify("VRChatに参加画面を開きました。参加を押してください。"), new HomeAction.OpenJoinScreen(room)],
        };
    }

    /// <summary>相手から招待リクエストが届いた。</summary>
    public IReadOnlyList<HomeAction> InviteRequested(string id, string senderId, DateTimeOffset createdAt, DateTimeOffset now)
    {
        if (!Accept(id, senderId, createdAt, now) || CurrentRoom is null) return [];
        if (_pending is not null && !IsPreferredHost)
        {
            _deferred = now; // 相手の部屋に集まるのを優先し、来なければ自分が招く。
            return [];
        }
        return Invite(now);
    }

    public IReadOnlyList<HomeAction> InviteSent(Location room, bool success, DateTimeOffset now)
    {
        if (success) return [new HomeAction.Notify("相手をこの部屋に招待しました。")];
        if (room.OwnerId == Settings.PartnerId && room.IsSameRoom(CurrentRoom) && Settings.Sharing)
        {
            // 相手の部屋に自分だけ残っていて招待できない場合は、相手の新しい部屋へこちらが移る。
            _pending = new(Purpose.Arrival, now);
            return [new HomeAction.RequestInvite()];
        }
        return [];
    }

    /// <summary>相手がVRChatにいない、または申し込みを送れなかった。</summary>
    public IReadOnlyList<HomeAction> PartnerUnavailable(string reason)
    {
        if (_pending is not { } p) return [];
        _pending = null;
        return p.Purpose == Purpose.Launch
            ? [new HomeAction.Notify($"{reason} 自分のホームで始めます。"), new HomeAction.Launch(null)]
            : [new HomeAction.Notify(reason)];
    }

    /// <summary>約1秒ごとに呼び、待ち時間切れを処理する。</summary>
    public IReadOnlyList<HomeAction> Tick(DateTimeOffset now)
    {
        if (_pending is { Purpose: Purpose.Launch } launch && now - launch.At >= LaunchWait)
        {
            _pending = null;
            return [new HomeAction.Notify("相手から応答がないため、自分のホームで始めます。"), new HomeAction.Launch(null)];
        }
        if (_deferred is not null && CurrentRoom is not null && (_pending is null || now - _pending.At >= HostGrace))
            return Invite(now);
        if (_pending is { } p && now - p.At > InGameWait)
        {
            _pending = null;
            return p.Purpose == Purpose.Button
                ? [new HomeAction.Notify("相手から応答がありません。ゲーム内の「ホームに帰る」で自分のホームに戻れます。")]
                : [new HomeAction.Notify("相手はホームにいないようです。このまま待っていれば、相手が来たときに自動で招待します。")];
        }
        return [];
    }

    private IReadOnlyList<HomeAction> Invite(DateTimeOffset now)
    {
        _deferred = null;
        if (!Settings.Sharing || CurrentRoom is null || now - _lastInvite < InviteInterval) return [];
        _lastInvite = now;
        ClearPending();
        return [new HomeAction.SendInvite(CurrentRoom)];
    }

    private bool Accept(string id, string senderId, DateTimeOffset createdAt, DateTimeOffset now)
    {
        if (!Settings.Sharing || senderId != Settings.PartnerId) return false;
        if (now - createdAt > MessageLifetime) return false;
        if (_seen.Count > 1000) _seen.Clear();
        return _seen.Add(id);
    }

    private void ClearPending() => (_pending, _deferred) = (null, null);

    private bool IsShared(Location l) =>
        l.WorldId == Settings.HomeWorldId && (l.OwnerId == Settings.MyId || l.OwnerId == Settings.PartnerId);
}
