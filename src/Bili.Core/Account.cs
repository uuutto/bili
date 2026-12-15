using System.Text.Json;

namespace Bili.Core;

// Only these public fields leave the browser's account status check.
public sealed record Viewer(long Id, string Name, string Face);
public enum LoginState
{
    Unavailable, Guest, Verified
}

public sealed record AccountStatus(LoginState State, Viewer? User = null)
{
    public const string LoginPage = "https://passport.bilibili.com/login?gourl=https%3A%2F%2Fwww.bilibili.com%2F";
    public const string StatusPage = "https://api.bilibili.com/x/web-interface/nav";
    public static AccountStatus Unknown { get; } = new(LoginState.Unavailable);
    public static AccountStatus Guest { get; } = new(LoginState.Guest);

    public static bool IsHost(string link, string host) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase);

    public static bool IsPassport(string link) => IsHost(link, "passport.bilibili.com");
    public static bool IsReturn(string link) => IsHost(link, "www.bilibili.com") &&
        new Uri(link).AbsolutePath == "/";

    public static AccountStatus Parse(ReadOnlyMemory<byte> json)
    {
        if (json.Length is < 2 or > 262144)
            return Unknown;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var root = doc.RootElement;
            var code = root.At("code");
            if (code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out int status))
                return Unknown;
            var data = root.At("data");
            var flag = data.At("isLogin").ValueKind;
            if (status == -101 && flag == JsonValueKind.True)
                return Unknown;
            if (status == -101 || status == 0 && flag == JsonValueKind.False)
                return Guest;
            if (status != 0 || flag != JsonValueKind.True)
                return Unknown;
            long uid = data.Long("mid");
            if (uid < 1)
                return Unknown;
            var name = Catalog.Clean(data.Text("uname"), 48);
            name = new string(name.Where(c => !char.IsControl(c) && c is not (>= '\u202a' and <= '\u202e') and not (>= '\u2066' and <= '\u2069')).ToArray()).Trim();
            return new(LoginState.Verified, new Viewer(uid, name.Length == 0 ? $"UID {uid}" : name, Address.Image(data.Text("face"))));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return Unknown;
        }
    }
}

/// <summary>
/// Records one opaque, randomly generated WebView2 profile identifier. No cookie,
/// account details or authentication tokens are serialized here. Interrupted
/// sign-ins and interrupted local logout are both treated as cleanup requests.
/// </summary>
public sealed class AccountLedger
{
    public string DirectoryPath
    {
        get;
    }
    public string BrowserRoot => Path.Combine(DirectoryPath, "Browser");
    string Marker => Path.Combine(DirectoryPath, "session");
    public string? Profile
    {
        get; private set;
    }
    public bool Active
    {
        get; private set;
    }
    public bool NeedsCleanup => Profile != null && !Active;
    // Only the instance which began a live sign-in can finish it. A pending
    // marker read after a restart is strictly a request to erase that profile.
    bool canCommit;
    public AccountLedger(string directory)
    {
        DirectoryPath = Path.GetFullPath(directory);
        if (!File.Exists(Marker) || new FileInfo(Marker).Length > 100)
            return;
        var parts = File.ReadAllText(Marker).Split('|');
        if (parts.Length != 2 || !Guid.TryParseExact(parts[1], "N", out Guid id) || id == Guid.Empty)
            return;
        Profile = "bili" + id.ToString("N");
        Active = parts[0] == "active";
    }
    void Write(string profile, bool active)
    {
        Directory.CreateDirectory(DirectoryPath);
        var draft = Marker + ".new";
        File.WriteAllText(draft, (active ? "active|" : "pending|") + profile[4..]);
        File.Move(draft, Marker, true);
        Profile = profile;
        Active = active;
    }
    public string Begin()
    {
        if (Profile != null)
            throw new InvalidOperationException("请先退出之前的账号。");
        string id = "bili" + Guid.NewGuid().ToString("N");
        Write(id, false);
        canCommit = true;
        return id;
    }
    public void Commit(string profile, AccountStatus verified)
    {
        if (!canCommit || Profile != profile || Active || verified.State != LoginState.Verified || verified.User is not { Id: > 0 })
            throw new InvalidOperationException("账号尚未验证。");
        Write(profile, true);
        canCommit = false;
    }
    public void Retire(string profile)
    {
        if (Profile != profile)
            throw new InvalidOperationException("会话已变更。");
        canCommit = false;
        if (Active)
            Write(profile, false);
    }
    public void Erased(string profile)
    {
        if (Active || Profile != profile)
            throw new InvalidOperationException("会话仍在使用。");
        File.Delete(Marker);
        canCommit = false;
        Profile = null;
    }
}
