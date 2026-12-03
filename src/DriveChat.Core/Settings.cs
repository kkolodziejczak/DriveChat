using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DriveChat.Core;

/// <summary>A chat this PC uses. Its team id pins the founder's key, so the folder cannot be swapped for another chat.</summary>
public sealed record ChatPlace(string Folder, string Team);

/// <summary>Who uses this PC, and in which chats.</summary>
public sealed record Settings(string Name, string Handle, IReadOnlyList<ChatPlace> Chats)
{
    public static string Home => Environment.GetEnvironmentVariable("DRIVECHAT_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveChat");

    private static string FilePath => Path.Combine(Home, "settings.json");

    /// <summary>This PC's key. Never a different one than before: a new key would be a stranger in every chat.</summary>
    public static IdentityKey OpenKey()
    {
        var key = IdentityKey.OfThisPc(KeyName);
        var path = Path.Combine(Home, "key-id.txt");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Home);
            File.WriteAllText(path, key.Id);
        }
        else if (File.ReadAllText(path) != key.Id)
        {
            key.Dispose();
            throw new ChatException("This PC's DriveChat key is not available right now. Restart Windows and try again.");
        }
        return key;
    }

    private static string KeyName => $"DriveChat-{ShortHash(Home.ToUpperInvariant())}";

    public static Settings Create(string name, string handle, IReadOnlyList<ChatPlace>? chats = null) =>
        string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80 ? throw new ChatException("Enter a name of up to 80 characters.")
        : !Names.IsPlainText(name.Trim()) ? throw new ChatException("The name has characters that cannot be shown.")
        : new Settings(name.Trim(), Names.Require(handle.Trim(), "handle"), chats ?? []);

    /// <summary>Adds the chat in this folder, or starts one there when it is empty and <paramref name="startNew"/> is set. A chat that moved gets its new folder.</summary>
    public (Settings Settings, ChatPlace Chat) WithChat(string folder, IdentityKey key, bool startNew)
    {
        if (!Path.IsPathFullyQualified(folder)) throw new ChatException("Enter the full path of the chat folder.");
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var shared = new SharedFolder(folder);
        var team = shared.Contents() switch
        {
            FolderContents.Chat => shared.FindTeam() ?? throw new ChatException("This chat is still downloading. Try again when OneDrive has finished."),
            FolderContents.Empty when startNew => shared.StartChat(key),
            FolderContents.Empty => throw new ChatException("This folder is empty. Start a new chat there, or wait until OneDrive has downloaded the chat."),
            _ => throw new ChatException("This folder has other files in it. Choose a chat folder or an empty one."),
        };
        var place = new ChatPlace(folder, team);
        // A known chat that was moved keeps its place in the list.
        return (this with { Chats = Chats.Any(c => c.Team == team) ? Chats.Select(c => c.Team == team ? place : c).ToList() : [.. Chats, place] }, place);
    }

    public Settings WithoutChat(ChatPlace place) => this with { Chats = Chats.Where(c => c != place).ToList() };

    /// <summary>The folder's name, with a number where several chats share one.</summary>
    public string TitleOf(ChatPlace place)
    {
        var name = NameOf(place);
        var sameName = Chats.Where(c => string.Equals(NameOf(c), name, StringComparison.OrdinalIgnoreCase)).ToList();
        var at = sameName.IndexOf(place);
        return at <= 0 ? name : $"{name} ({at + 1})";
    }

    private static string NameOf(ChatPlace place) => Path.GetFileName(place.Folder) is { Length: > 0 } name ? name : place.Folder;

    public static string StatePathOf(ChatPlace place) =>
        Path.Combine(Home, $"state-{ShortHash(place.Team)}.db");

    public static Settings? Load()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) is { } raw ? Create(raw.Name ?? "", raw.Handle ?? "", raw.Chats) : null;
        }
        catch (JsonException) { throw new ChatException($"Settings are damaged: {FilePath}. Delete that file and start again."); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Home);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, FilePath, overwrite: true);
    }

    private static string ShortHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
}
