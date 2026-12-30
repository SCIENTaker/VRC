using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FutariNoHome.Core;
using Microsoft.Win32;

namespace FutariNoHome;

public sealed record AppSettings
{
    public string HomeWorldId { get; init; } = "";
    public string PartnerId { get; init; } = "";
    public string Contact { get; init; } = "";
    public string MyId { get; init; } = "";
    public string MyName { get; init; } = "";
    /// <summary>DPAPI(CurrentUser)で暗号化したセッション。</summary>
    public string? ProtectedSession { get; init; }
    public string? SteamPath { get; init; }
    public bool Desktop { get; init; }
    public bool AutoOpen { get; init; } = true;
    public bool Sharing { get; init; } = true;

    public bool IsReady => Ids.IsWorld(HomeWorldId) && Ids.IsUser(PartnerId) && Ids.IsUser(MyId) && PartnerId != MyId
        && VRChatApi.IsValidContact(Contact);
}

public sealed class SettingsStore
{
    private readonly string _path;
    public AppSettings Current { get; private set; }

    public SettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FutariNoHome", "settings.json");
        try { Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Current = new(); }
    }

    public void Save(AppSettings next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(next));
        File.Move(temp, _path, true);
        Current = next;
    }

    public static string Protect(string session) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(session), null, DataProtectionScope.CurrentUser));

    public string? ReadSession()
    {
        if (Current.ProtectedSession is not { } p) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(p), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }
}

public static class AutoStart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Enabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key);
            return k?.GetValue("FutariNoHome") is not null;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue("FutariNoHome", $"\"{Environment.ProcessPath}\" --tray");
            else k.DeleteValue("FutariNoHome", false);
        }
    }
}
