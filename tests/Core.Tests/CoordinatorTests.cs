using FutariNoHome.Core;

namespace FutariNoHome.Tests;

public class CoordinatorTests
{
    private static readonly DateTimeOffset Zero = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(double s) => Zero.AddSeconds(s);
    private static HomeCoordinator New(string me = T.A, string partner = T.B) => new(new(me, partner, T.Home));
    private static IEnumerable<HomeAction> Do(IEnumerable<HomeAction> a) => a.Where(x => x is not HomeAction.Notify);
    private static Location L(string s) => Location.TryParse(s)!;

    /// <summary>自分のホームで落ち着いている状態。</summary>
    private static HomeCoordinator Settled(string me = T.A, string partner = T.B)
    {
        var c = New(me, partner);
        c.RoomChanged(T.Room(me), false, At(0));
        c.PartnerUnavailable("不在");
        return c;
    }

    [Fact]
    public void 起動時に招待が届けば相手の部屋で起動する()
    {
        var c = New();
        Assert.Equal([new HomeAction.RequestInvite()], Do(c.ButtonPressed(false, At(0))));
        Assert.Equal([new HomeAction.Launch(L(T.Room(T.B)))], Do(c.InviteReceived("n", T.B, T.Room(T.B), At(1), At(1))));
        Assert.Empty(Do(c.Tick(At(20))));
    }

    [Fact]
    public void 応答がなければ10秒で通常起動する()
    {
        var c = New();
        c.ButtonPressed(false, At(0));
        Assert.Empty(c.Tick(At(9)));
        Assert.Equal([new HomeAction.Launch(null)], Do(c.Tick(At(10))));
        Assert.Empty(c.InviteReceived("n", T.B, T.Room(T.B), At(11), At(11)));
    }

    [Fact]
    public void 相手が不在ならすぐ通常起動する()
    {
        var c = New();
        c.ButtonPressed(false, At(0));
        Assert.Equal([new HomeAction.Launch(null)], Do(c.PartnerUnavailable("不在")));
    }

    [Fact]
    public void ホームに着いたら申し込み届いた招待を1回だけ開く()
    {
        var c = New();
        Assert.Equal([new HomeAction.RequestInvite()], c.RoomChanged(T.Room(T.A), false, At(0)));
        Assert.Equal([new HomeAction.OpenJoinScreen(L(T.Room(T.B)))], Do(c.InviteReceived("n1", T.B, T.Room(T.B), At(1), At(1))));
        Assert.Empty(c.InviteReceived("n2", T.B, T.Room(T.B), At(2), At(2)));
    }

    [Theory]
    [InlineData(T.Other, T.A, "")]
    [InlineData(T.Home, T.C, "")]
    [InlineData(T.Home, T.A, "~canRequestInvite")]
    public void 共有ルームでない部屋では何もしない(string world, string owner, string extra)
    {
        var c = New();
        Assert.Empty(c.RoomChanged(T.Room(owner, 1, world) + extra, false, At(0)));
        Assert.Null(c.CurrentRoom);
        Assert.Empty(c.InviteRequested("n", T.B, At(1), At(1)));
    }

    [Fact]
    public void 復元した部屋や同じ部屋への入り直しでは申し込まない()
    {
        var c = New();
        Assert.Empty(c.RoomChanged(T.Room(T.A), true, At(0)));
        Assert.NotNull(c.CurrentRoom);
        c.RoomChanged(null, false, At(1));
        Assert.Empty(c.RoomChanged(T.Room(T.A), false, At(2)));
    }

    [Fact]
    public void 在室中の相手からのリクエストに招待を返す() =>
        Assert.Equal([new HomeAction.SendInvite(L(T.Room(T.A)))], Settled().InviteRequested("n", T.B, At(20), At(20)));

    [Fact]
    public void 自動招待の条件が1つでも欠ければ拒否する()
    {
        Assert.Empty(Settled().InviteRequested("n", T.C, At(20), At(20)));          // 相手ではない
        Assert.Empty(Settled().InviteRequested("n", T.B, At(20), At(81)));          // 古い
        Assert.Empty(New().InviteRequested("n", T.B, At(20), At(20)));              // 在室していない

        var off = Settled();
        off.UpdateSettings(off.Settings with { Sharing = false });
        Assert.Empty(off.InviteRequested("n", T.B, At(20), At(20)));                // 共有しない

        var exited = Settled();
        exited.VRChatExited();
        Assert.Empty(exited.InviteRequested("n", T.B, At(20), At(20)));             // VRChatが終了

        var twice = Settled();
        Assert.Single(twice.InviteRequested("n1", T.B, At(20), At(20)));
        Assert.Empty(twice.InviteRequested("n1", T.B, At(20), At(40)));             // 同じ要求
        Assert.Single(twice.InviteRequested("n2", T.B, At(41), At(41)));
        Assert.Empty(twice.InviteRequested("n3", T.B, At(45), At(45)));             // 10秒未満
    }

    [Theory]
    [InlineData(T.C, T.Home, T.B)]
    [InlineData(T.B, T.Other, T.B)]
    [InlineData(T.B, T.Home, T.C)]
    public void 不正な招待では移動しない(string sender, string world, string owner)
    {
        var c = New();
        c.RoomChanged(T.Room(T.A), false, At(0));
        Assert.Empty(c.InviteReceived("n", sender, T.Room(owner, 1, world), At(1), At(1)));
    }

    [Fact]
    public void 申し込んでいない招待では移動しない() =>
        Assert.Empty(Settled().InviteReceived("n", T.B, T.Room(T.B), At(60), At(60)));

    [Fact]
    public void 共有しない間は公開も申し込みもしない()
    {
        var c = new HomeCoordinator(new(T.A, T.B, T.Home) { Sharing = false });
        Assert.Empty(c.RoomChanged(T.Room(T.A), false, At(0)));
        Assert.Equal([new HomeAction.Launch(null)], c.ButtonPressed(false, At(1)));
    }

    [Fact]
    public void 帰宅後に別のワールドへ移ったら邪魔をしない()
    {
        var c = New();
        c.RoomChanged(T.Room(T.A), false, At(0));
        c.RoomChanged(T.Room(T.C, 9, T.Other), false, At(5));
        Assert.Empty(c.InviteReceived("n", T.B, T.Room(T.B), At(6), At(6)));
    }

    [Fact]
    public void 待っている間に自分で起動したら通常起動を重ねない()
    {
        var c = New();
        c.ButtonPressed(false, At(0));
        c.RoomChanged(T.Room(T.A), false, At(5));
        Assert.Empty(Do(c.Tick(At(12))));
    }

    [Fact]
    public void 持ち主の部屋へ招待できなければ相手の新しい部屋へ移る()
    {
        var b = New(T.B, T.A);
        b.RoomChanged(T.Room(T.A, 1), false, At(0));
        var invite = Assert.IsType<HomeAction.SendInvite>(Assert.Single(b.InviteRequested("n", T.A, At(100), At(100))));
        Assert.Equal([new HomeAction.RequestInvite()], b.InviteSent(invite.Room, false, At(101)));
        Assert.Equal([new HomeAction.OpenJoinScreen(L(T.Room(T.A, 2)))], Do(b.InviteReceived("m", T.A, T.Room(T.A, 2), At(102), At(102))));
    }

    /// <summary>2台のアプリをつなぎ、帰宅のずれと通信の遅れを変えて、必ず1つの部屋に集まることを確かめる。</summary>
    [Theory]
    [MemberData(nameof(Timings))]
    public void どの順番で帰っても1つの部屋に集まる(double arriveA, double arriveB, double latency)
    {
        var apps = new Dictionary<string, HomeCoordinator> { [T.A] = New(T.A, T.B), [T.B] = New(T.B, T.A) };
        var queue = new PriorityQueue<Action, double>();
        var opened = new List<(string Who, Location Room)>();
        var id = 0;

        void Run(string me, IReadOnlyList<HomeAction> actions, double t)
        {
            var partner = me == T.A ? T.B : T.A;
            foreach (var a in actions)
            {
                var n = $"n{id++}";
                var at = t + latency;
                if (a is HomeAction.RequestInvite)
                    queue.Enqueue(() => Run(partner, apps[partner].InviteRequested(n, me, At(t), At(at)), at), at);
                else if (a is HomeAction.SendInvite s)
                {
                    queue.Enqueue(() => Run(partner, apps[partner].InviteReceived(n, me, s.Room.ToString(), At(t), At(at)), at), at);
                    Run(me, apps[me].InviteSent(s.Room, true, At(t)), t);
                }
                else if (a is HomeAction.OpenJoinScreen o)
                {
                    opened.Add((me, o.Room));
                    queue.Enqueue(() => Run(me, apps[me].RoomChanged(o.Room.ToString(), false, At(t + 3)), t + 3), t + 3);
                }
            }
        }

        queue.Enqueue(() => Run(T.A, apps[T.A].RoomChanged(T.Room(T.A), false, At(arriveA)), arriveA), arriveA);
        queue.Enqueue(() => Run(T.B, apps[T.B].RoomChanged(T.Room(T.B), false, At(arriveB)), arriveB), arriveB);
        for (var i = 0; i < 90; i++)
        {
            double t = i + 0.05;
            queue.Enqueue(() => { foreach (var u in apps.Keys) Run(u, apps[u].Tick(At(t)), t); }, t);
        }
        while (queue.TryDequeue(out var step, out _)) step();

        Assert.True(apps[T.A].CurrentRoom!.IsSameRoom(apps[T.B].CurrentRoom));
        Assert.Single(opened);
    }

    public static TheoryData<double, double, double> Timings()
    {
        var data = new TheoryData<double, double, double>();
        foreach (var latency in new[] { 0.2, 1, 3 })
            foreach (var gap in new[] { 0, 0.1, 0.5, 2, 5, 9, 12, 25, 40 })
            {
                data.Add(0, gap, latency);
                if (gap > 0) data.Add(gap, 0, latency);
            }
        return data;
    }
}
