using System.Text.RegularExpressions;

namespace FutariNoHome.Core;

/// <summary>
/// 共有ルームになり得る、Inviteの部屋だけを表すlocation。
/// 外部から受け取った文字列は、必ず <see cref="TryParse"/> を通してから使う。
/// </summary>
public sealed partial record Location
{
    public string WorldId { get; }
    public string InstanceName { get; }
    public string OwnerId { get; }
    public string? Region { get; }
    public string? Nonce { get; }

    private Location(string worldId, string instanceName, string ownerId, string? region, string? nonce) =>
        (WorldId, InstanceName, OwnerId, Region, Nonce) = (worldId, instanceName, ownerId, region, nonce);

    /// <summary>コロンより後ろの部分。</summary>
    public string InstanceId =>
        $"{InstanceName}~private({OwnerId})"
        + (Region is null ? "" : $"~region({Region})")
        + (Nonce is null ? "" : $"~nonce({Nonce})");

    public override string ToString() => $"{WorldId}:{InstanceId}";

    /// <summary>nonceや地域の表記に左右されずに、同じ部屋かを比べる。</summary>
    public bool IsSameRoom(Location? other) =>
        other is not null && WorldId == other.WorldId && InstanceName == other.InstanceName && OwnerId == other.OwnerId;

    public static Location? TryParse(string? text)
    {
        if (text is null || text.Length > 400) return null;
        var m = Pattern().Match(text);
        if (!m.Success) return null;

        string? owner = null, region = null, nonce = null;
        foreach (Capture c in m.Groups["tag"].Captures)
        {
            var open = c.Value.IndexOf('(');
            // 引数のない目印(canRequestInviteなど)が付く部屋は、共有ルームにしない。
            if (open < 0) return null;
            var name = c.Value[1..open];
            var value = c.Value[(open + 1)..^1];
            switch (name)
            {
                case "private" when owner is null && Ids.IsUser(value): owner = value; break;
                case "region" when region is null: region = value; break;
                case "nonce" when nonce is null: nonce = value; break;
                default: return null;
            }
        }
        return owner is null ? null : new Location(m.Groups["world"].Value, m.Groups["name"].Value, owner, region, nonce);
    }

    [GeneratedRegex(@"\A(?<world>wrld_[0-9a-fA-F-]{36}):(?<name>[0-9A-Za-z]{1,40})(?<tag>~[A-Za-z]+(?:\([0-9A-Za-z_-]{1,80}\))?)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

public static partial class Ids
{
    public static bool IsUser(string? s) => s is not null && UserExact().IsMatch(s);
    public static bool IsWorld(string? s) => s is not null && WorldExact().IsMatch(s);

    /// <summary>IDまたはURLからワールドIDを取り出す。</summary>
    public static string? FindWorld(string? s) => WorldAny().Match(s ?? "") is { Success: true } m ? m.Value : null;

    /// <summary>IDまたはプロフィールのURLからユーザーIDを取り出す。</summary>
    public static string? FindUser(string? s)
    {
        s = s?.Trim() ?? "";
        if (UserAny().Match(s) is { Success: true } m) return m.Value;
        // 古いアカウントは usr_ で始まらない10文字のIDを持つ。
        if (LegacyExact().IsMatch(s)) return s;
        return LegacyUrl().Match(s) is { Success: true } u ? u.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\A(?:usr_[0-9a-fA-F-]{36}|[0-9A-Za-z]{10})\z")] private static partial Regex UserExact();
    [GeneratedRegex(@"\Awrld_[0-9a-fA-F-]{36}\z")] private static partial Regex WorldExact();
    [GeneratedRegex(@"wrld_[0-9a-fA-F-]{36}")] private static partial Regex WorldAny();
    [GeneratedRegex(@"usr_[0-9a-fA-F-]{36}")] private static partial Regex UserAny();
    [GeneratedRegex(@"\A[0-9A-Za-z]{10}\z")] private static partial Regex LegacyExact();
    [GeneratedRegex(@"/user/([0-9A-Za-z]{10})(?:[/?#]|\z)")] private static partial Regex LegacyUrl();
}
