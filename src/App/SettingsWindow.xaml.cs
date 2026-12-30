using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using FutariNoHome.Core;

namespace FutariNoHome;

public partial class SettingsWindow : Window
{
    private readonly SettingsStore _store;
    private readonly VRChatApi? _api;
    private CancellationTokenSource? _login;

    public SettingsWindow(SettingsStore store, VRChatApi? api)
    {
        InitializeComponent();
        (_store, _api) = (store, api);
        var s = store.Current;
        (WorldBox.Text, PartnerBox.Text, ContactBox.Text) = (s.HomeWorldId, s.PartnerId, s.Contact);
        (AutoOpenCheck.IsChecked, DesktopCheck.IsChecked, AutoStartCheck.IsChecked) = (s.AutoOpen, s.Desktop, AutoStart.Enabled);
        ShowLogin();
    }

    private bool LoggedIn => _store.Current.ProtectedSession is not null;

    private void ShowLogin()
    {
        CodeText.Visibility = Visibility.Collapsed;
        LoginText.Text = LoggedIn ? $"VRChatにログイン中: {_store.Current.MyName}" : "VRChatにログインしていません。";
        LoginButton.Content = LoggedIn ? "ログアウト" : "ブラウザでログイン";
    }

    private async void OnLogin(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        if (_login is not null) { _login.Cancel(); return; }
        if (LoggedIn) { await LogoutAsync(); return; }

        var contact = ContactBox.Text.Trim();
        if (!VRChatApi.IsValidContact(contact))
        {
            ErrorText.Text = "先に、連絡先を半角で入力してください。";
            return;
        }
        if (MessageBox.Show(this,
            "このアプリは、VRChatの非公式な機能を使います。\n\n" +
            "VRChatのガイドラインは、アプリがログイン情報を求めたり、ログイン状態を保存したりすることを禁じています。" +
            "このアプリはパスワードを扱いませんが、ログイン状態はこのPCに暗号化して保存します。\n\n" +
            "そのため、VRChatのアカウントが停止などの処分を受ける可能性があります。\n\n承知のうえでログインしますか?",
            "ログインの前に", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        _login = new CancellationTokenSource();
        try
        {
            using var api = new VRChatApi(contact, null);
            var code = await api.BeginLoginAsync(_login.Token);
            if (code.SafeUrl is not { } url) throw new VRChatApiException("VRChatから正しい承認ページを受け取れませんでした。");
            CodeText.Text = code.UserCode;
            CodeText.Visibility = Visibility.Visible;
            LoginText.Text = "ブラウザで開いたVRChatのページで、このコードを確認して承認してください。";
            LoginButton.Content = "ログインをやめる";
            using (Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })) { }

            if (!await api.WaitForLoginAsync(code, _login.Token)) throw new VRChatApiException("時間切れです。もう一度ログインしてください。");
            var me = await api.GetCurrentUserAsync(_login.Token);
            if (!Ids.IsUser(me.Id)) throw new VRChatApiException("ユーザーIDを読み取れませんでした。");
            _store.Save(_store.Current with
            {
                Contact = contact, MyId = me.Id, MyName = me.DisplayName ?? "", ProtectedSession = SettingsStore.Protect(api.Session!),
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception x) when (x is VRChatApiException or IOException or Win32Exception) { ErrorText.Text = x.Message; }
        finally
        {
            _login = null;
            ShowLogin();
        }
    }

    private async Task LogoutAsync()
    {
        LoginButton.IsEnabled = false;
        // 通信に失敗しても、このPCに保存したセッションは必ず消す。
        _store.Save(_store.Current with { ProtectedSession = null, MyName = "" });
        try { if (_api is not null) await _api.LogoutAsync(); }
        catch (VRChatApiException) { ErrorText.Text = "このPCのログイン情報は消しました。VRChat側のログアウトは確認できませんでした。"; }
        LoginButton.IsEnabled = true;
        ShowLogin();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var world = Ids.FindWorld(WorldBox.Text);
        var partner = Ids.FindUser(PartnerBox.Text);
        var contact = ContactBox.Text.Trim();
        ErrorText.Text =
            world is null ? "ホームワールドには、wrld_ で始まるIDか、VRChatのワールドページのURLを入力してください。"
            : partner is null ? "相手には、usr_ で始まるIDか、VRChatのプロフィールページのURLを入力してください。"
            : partner == _store.Current.MyId ? "相手の欄に、あなた自身のIDが入っています。"
            : !VRChatApi.IsValidContact(contact) ? "連絡先を半角で入力してください。"
            : "";
        if (ErrorText.Text != "") return;

        try
        {
            _store.Save(_store.Current with
            {
                HomeWorldId = world!, PartnerId = partner!, Contact = contact,
                AutoOpen = AutoOpenCheck.IsChecked == true, Desktop = DesktopCheck.IsChecked == true,
            });
            if (AutoStart.Enabled != (AutoStartCheck.IsChecked == true)) AutoStart.Enabled = AutoStartCheck.IsChecked == true;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            ErrorText.Text = "設定を保存できませんでした。" + x.Message;
            return;
        }
        DialogResult = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _login?.Cancel();
        base.OnClosed(e);
    }
}
