using System.Diagnostics;
using System.IO;
using FutariNoHome.Core;
using Microsoft.Win32;

namespace FutariNoHome;

public sealed class VRChatLauncher(Func<AppSettings> settings, Func<string?> askSteam) : IVRChatLauncher
{
    public bool IsRunning
    {
        get
        {
            var all = Process.GetProcessesByName("VRChat");
            foreach (var p in all) p.Dispose();
            return all.Length > 0;
        }
    }

    public void Launch(Location? room)
    {
        var steam = FindSteam() ?? throw new InvalidOperationException("Steamが見つかりません。Steamから直接VRChatを起動してください。");
        var info = new ProcessStartInfo(steam) { UseShellExecute = false };
        info.ArgumentList.Add("-applaunch");
        info.ArgumentList.Add("438100");
        if (settings().Desktop) info.ArgumentList.Add("--no-vr");
        // roomは検証済みのLocationからだけ作られるので、受信した文字列がそのまま渡ることはない。
        if (room is not null) info.ArgumentList.Add($"vrchat://launch?id={room}");
        using var _ = Process.Start(info);
    }

    public void OpenJoinScreen(Location room)
    {
        using var _ = Process.Start(new ProcessStartInfo($"vrchat://launch?id={room}&launch=1") { UseShellExecute = true });
    }

    private string? FindSteam()
    {
        if (settings().SteamPath is { } saved && File.Exists(saved)) return saved;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return key?.GetValue("SteamExe") is string path && File.Exists(path) ? path : askSteam();
    }
}
