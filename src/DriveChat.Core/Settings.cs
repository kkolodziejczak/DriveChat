using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DriveChat.Core;

/// <summary>Who uses this PC and where the shared folder is. Build it with <see cref="Create"/>.</summary>
public sealed record Settings(string Folder, string Name, string Handle)
{
    public static string Home => Environment.GetEnvironmentVariable("DRIVECHAT_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveChat");

    private static string FilePath => Path.Combine(Home, "settings.json");

    /// <summary>One local database per shared folder, so switching folders never mixes their history.</summary>
    public string StatePath => Path.Combine(Home,
        $"state-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Folder.ToUpperInvariant())))[..12]}.db");

    public static Settings Create(string folder, string name, string handle)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80) throw new ChatException("Enter a name of up to 80 characters.");
        if (!Path.IsPathFullyQualified(folder)) throw new ChatException("Enter the full path of the shared folder.");
        return new Settings(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), name.Trim(), Names.Require(handle, "handle"));
    }

    public static Settings? Load()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            var raw = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath));
            return raw is null ? null : Create(raw.Folder ?? "", raw.Name ?? "", raw.Handle ?? "");
        }
        catch (JsonException) { throw new ChatException($"Settings are damaged: {FilePath}. Run setup again."); }
    }

    public void Save()
    {
        new SharedFolder(Folder).Prepare();
        Directory.CreateDirectory(Home);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }
}
