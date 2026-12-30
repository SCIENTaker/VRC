using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using FutariNoHome.Core;
using Forms = System.Windows.Forms;

namespace FutariNoHome;

public partial class MainWindow : Window
{
    private readonly SettingsStore _store;
    private readonly VRChatLauncher _launcher;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly LogWatcher _log = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "VRChat", "VRChat"));
    private Forms.NotifyIcon? _tray;
    private HomeEngine? _engine;
    private VRChatApi? _api;
    private CancellationTokenSource? _stream;
    private bool _connected, _exiting, _logFailed;

    public MainWindow(SettingsStore store)
    {
        InitializeComponent();
        _store = store;
        _launcher = new VRChatLauncher(() => _store.Current, AskSteam);
        PrivateCheck.IsChecked = !store.Current.Sharing;
        MessageText.Text = store.Current.IsReady ? "" : "はじめに「設定」を開いて、ログインと相手の登録をしてください。";
        Refresh(false);
        _timer.Tick += OnTick;
    }

    public void Start()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("開く", null, (_, _) => ShowWindow());
        menu.Items.Add("共有ホームへ", null, (_, _) => OnHome(this, new RoutedEventArgs()));
        menu.Items.Add("アプリを終了", null, (_, _) => Exit());
        _tray = new Forms.NotifyIcon { Icon = System.Drawing.SystemIcons.Application, Text = "ふたりのホーム", Visible = true, ContextMenuStrip = menu };
        _tray.DoubleClick += (_, _) => ShowWindow();
        Connect();
        _timer.Start();
    }

    private HomeSettings HomeSettings => new(_store.Current.MyId, _store.Current.PartnerId, _store.Current.HomeWorldId)
    {
        Sharing = _store.Current.Sharing,
        AutoOpen = _store.Current.AutoOpen,
    };

    /// <summary>保存した設定とセッションで動かし直す。</summary>
    private void Connect()
    {
        Disconnect();
        if (!_store.Current.IsReady) return;

        if (_engine is null)
        {
            _engine = new HomeEngine(new HomeCoordinator(HomeSettings), _launcher, TimeProvider.System);
            _engine.Message += Say;
            _engine.SessionExpired += OnSessionExpired;
        }
        else _engine.Coordinator.UpdateSettings(HomeSettings);

        if (_store.ReadSession() is not { } session)
        {
            Say("VRChatにログインしていません。「設定」からログインしてください。");
            return;
        }
        _engine.Api = _api = new VRChatApi(_store.Current.Contact, session);
        _stream = new CancellationTokenSource();
        _ = ListenAsync(new NotificationStream(session, _api.UserAgent), _stream.Token);
    }

    private void Disconnect()
    {
        _stream?.Cancel();
        _stream = null;
        _connected = false;
        if (_engine is not null) _engine.Api = null;
        _api?.Dispose();
        _api = null;
    }

    private async Task ListenAsync(NotificationStream stream, CancellationToken ct)
    {
        stream.ConnectionChanged += on => Dispatcher.BeginInvoke(() => { if (!ct.IsCancellationRequested) _connected = on; });
        stream.Received += n => Dispatcher.BeginInvoke(async () =>
        {
            if (!ct.IsCancellationRequested && _engine is { } e) await Guard(() => e.HandleAsync(n));
        });
        try { await Task.Run(() => stream.RunAsync(ct), ct); }
        catch (OperationCanceledException) { }
        catch (SessionExpiredException) { if (!ct.IsCancellationRequested) OnSessionExpired(); }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested) Say("相手との連絡が止まりました。アプリを起動し直してください。");
        }
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        Refresh(_launcher.IsRunning);
        if (_engine is not { } engine) return;
        IReadOnlyList<RoomChange> changes = [];
        try
        {
            changes = _log.Poll();
            _logFailed = false;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            if (!_logFailed) Say("VRChatのログを読めないため、帰宅を自動で検知できません。ボタンは使えます。");
            _logFailed = true;
        }
        foreach (var c in changes) await Guard(() => engine.HandleAsync(c));
        await Guard(engine.TickAsync);
    }

    private async Task Guard(Func<Task> work)
    {
        try { await work(); }
        catch (Exception) { Say("処理中に問題が起きました。続くときは、アプリを起動し直してください。"); }
    }

    private void Refresh(bool running)
    {
        HomeButton.Content = running ? "共有ホームに帰る" : "共有ホームで始める";
        StatusText.Text = _engine?.Coordinator switch
        {
            null => "設定が必要です",
            { Settings.Sharing: false } => "共有していません",
            _ when !_connected => "接続していません",
            { CurrentRoom: not null } => "共有ホームにいます。相手が来たら自動で招待します",
            _ => "待機中です",
        };
    }

    private void Say(string message) => MessageText.Text = $"{DateTime.Now:HH:mm}  {message}";

    private async void OnHome(object sender, RoutedEventArgs e)
    {
        if (_engine is { } engine) await Guard(engine.StartAsync);
        else ShowSettings();
    }

    private void OnPrivate(object sender, RoutedEventArgs e)
    {
        _store.Save(_store.Current with { Sharing = PrivateCheck.IsChecked != true });
        _engine?.Coordinator.UpdateSettings(HomeSettings);
        Refresh(_launcher.IsRunning);
    }

    private void OnSettings(object sender, RoutedEventArgs e) => ShowSettings();

    private void ShowSettings()
    {
        ShowWindow();
        new SettingsWindow(_store, _api) { Owner = this }.ShowDialog();
        MessageText.Text = "";
        Connect();
        if (!_store.Current.IsReady) Say("設定がまだ終わっていません。");
    }

    private void OnSessionExpired()
    {
        _store.Save(_store.Current with { ProtectedSession = null });
        Disconnect();
        Say("VRChatへのログインが切れました。「設定」からログインし直してください。");
        _tray?.ShowBalloonTip(5000, "ふたりのホーム", "VRChatへのログインが切れました。", Forms.ToolTipIcon.Warning);
    }

    private string? AskSteam()
    {
        ShowWindow();
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "steam.exe の場所を選んでください", Filter = "Steam|steam.exe" };
        if (dialog.ShowDialog(this) != true) return null;
        _store.Save(_store.Current with { SteamPath = dialog.FileName });
        return dialog.FileName;
    }

    private void ShowWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 閉じても通知領域で動き続ける。
        if (!_exiting && _tray is not null) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }

    private void OnExit(object sender, RoutedEventArgs e) => Exit();

    private void Exit()
    {
        _exiting = true;
        _timer.Stop();
        Disconnect();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }
}
