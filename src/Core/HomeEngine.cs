namespace FutariNoHome.Core;

public interface IVRChatLauncher
{
    bool IsRunning { get; }
    void Launch(Location? room);
    void OpenJoinScreen(Location room);
}

/// <summary>
/// 調整役の判断を実行に移す。すべてのメソッドは同じスレッド(画面のスレッド)から呼ぶ。
/// </summary>
public sealed class HomeEngine(HomeCoordinator coordinator, IVRChatLauncher launcher, TimeProvider time)
{
    private bool _wasRunning;

    /// <summary>ログイン中だけ設定される。</summary>
    public IVRChatApi? Api { get; set; }
    public HomeCoordinator Coordinator => coordinator;
    public event Action<string>? Message;
    public event Action? SessionExpired;

    private DateTimeOffset Now => time.GetUtcNow();

    public Task StartAsync() => RunAsync(coordinator.ButtonPressed(launcher.IsRunning, Now));

    public Task HandleAsync(RoomChange c)
    {
        // 起動前のログから復元した部屋は、VRChatが動いていなければ使わない。
        var location = c.IsReplay && !launcher.IsRunning ? null : c.Location;
        return RunAsync(coordinator.RoomChanged(location, c.IsReplay, Now));
    }

    public Task HandleAsync(Notice n) => RunAsync(n.Kind == NoticeKind.Invite
        ? coordinator.InviteReceived(n.Id, n.SenderId, n.Location, n.CreatedAt, Now)
        : coordinator.InviteRequested(n.Id, n.SenderId, n.CreatedAt, Now));

    public async Task TickAsync()
    {
        var running = launcher.IsRunning;
        if (_wasRunning && !running) await RunAsync(coordinator.VRChatExited());
        _wasRunning = running;
        await RunAsync(coordinator.Tick(Now));
    }

    private async Task RunAsync(IReadOnlyList<HomeAction> actions)
    {
        foreach (var action in actions)
        {
            switch (action)
            {
                case HomeAction.Notify n: Message?.Invoke(n.Message); break;
                case HomeAction.OpenJoinScreen o: Try(() => launcher.OpenJoinScreen(o.Room)); break;
                case HomeAction.Launch l: Try(() => Launch(l.Room)); break;
                case HomeAction.RequestInvite: await RequestInviteAsync(); break;
                case HomeAction.SendInvite s: await SendInviteAsync(s.Room); break;
            }
        }
    }

    private void Launch(Location? room)
    {
        // 待っている間に利用者がVRChatを起動していたら、二重に起動しない。
        if (!launcher.IsRunning) launcher.Launch(room);
        else if (room is not null) launcher.OpenJoinScreen(room);
    }

    private void Try(Action run)
    {
        try { run(); }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Message?.Invoke(e.Message);
        }
    }

    private async Task RequestInviteAsync()
    {
        string? problem = null;
        if (Api is not { } api) problem = "VRChatにログインしていないため、相手に連絡できません。";
        else
        {
            try
            {
                var partner = coordinator.Settings.PartnerId;
                if (await api.IsInVRChatAsync(partner)) await api.RequestInviteAsync(partner);
                else problem = "相手はVRChatにいません。";
            }
            catch (VRChatApiException e) { problem = e.Message; Expired(e); }
        }
        if (problem is not null) await RunAsync(coordinator.PartnerUnavailable(problem));
    }

    private async Task SendInviteAsync(Location room)
    {
        var ok = false;
        try
        {
            if (Api is { } api)
            {
                await api.InviteAsync(coordinator.Settings.PartnerId, room);
                ok = true;
            }
        }
        catch (VRChatApiException e)
        {
            Message?.Invoke("招待を送れませんでした。" + e.Message);
            Expired(e);
            if (e is SessionExpiredException or RateLimitedException) return;
        }
        await RunAsync(coordinator.InviteSent(room, ok, Now));
    }

    private void Expired(VRChatApiException e)
    {
        if (e is SessionExpiredException) SessionExpired?.Invoke();
    }
}
