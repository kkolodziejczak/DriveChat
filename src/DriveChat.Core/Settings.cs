using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DriveChat.Core;

/// <summary>Who uses this PC, where the shared folder is, and which team to trust (empty: no team yet).</summary>
public sealed record Settings(string Folder, string Name, string Handle, string Team = "")
{
    public static string Home => Environment.GetEnvironmentVariable("DRIVECHAT_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveChat");

    private static string FilePath => Path.Combine(Home, "settings.json");

    /// <summary>One local database per shared folder and team, so switching never mixes their history.</summary>
    public string StatePath => Path.Combine(Home, $"state-{ShortHash(Folder.ToUpperInvariant() + "|" + Team)}.db");

    public static string KeyName => $"DriveChat-{ShortHash(Home.ToUpperInvariant())}";

    public static Settings Create(string folder, string name, string handle)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80) throw new ChatException("Enter a name of up to 80 characters.");
        if (!Path.IsPathFullyQualified(folder)) throw new ChatException("Enter the full path of the shared folder.");
        return new Settings(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), name.Trim(), Names.Require(handle, "handle"));
    }

    /// <summary>Fails if the folder belongs to another team than the invite.</summary>
    public Settings Join(Invite invite) => new SharedFolder(Folder).TeamId() == invite.Team
        ? this with { Team = invite.Team }
        : throw new ChatException("This folder does not belong to the team that invited you, or OneDrive has not downloaded it yet.");

    /// <summary>Makes this person's key the first owner of a new team.</summary>
    public Settings StartTeam(IdentityKey key)
    {
        new SharedFolder(Folder).StartTeam(key.PublicKey);
        return this with { Team = key.Id };
    }

    public static Settings? Load()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            var raw = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath));
            return raw is null ? null : Create(raw.Folder ?? "", raw.Name ?? "", raw.Handle ?? "") with { Team = raw.Team ?? "" };
        }
        catch (JsonException) { throw new ChatException($"Settings are damaged: {FilePath}. Run setup again."); }
    }

    public void Save()
    {
        new SharedFolder(Folder).Prepare();
        Directory.CreateDirectory(Home);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }

    private static string ShortHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
}
