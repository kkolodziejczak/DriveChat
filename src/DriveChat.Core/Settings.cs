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
            WholeFile.Create(path, key.Id);
        }
        if (File.ReadAllText(path) != key.Id)
        {
            key.Dispose();
            throw new ChatException("This PC's DriveChat key is not available right now. Restart Windows and try again.");
        }
        return key;
    }

    private static string KeyName => $"DriveChat-{ShortHash(Home.ToUpperInvariant())}";

    public static Settings Create(string name, string handle, IReadOnlyList<ChatPlace>? chats = null) =>
        string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80 ? throw new ChatException("Enter a name of up to 80 characters.")
        : !Names.IsPersonName(name.Trim()) ? throw new ChatException("The name has characters that cannot be shown.")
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
            FolderContents.Missing => throw new ChatException($"Folder not found: {folder}"),
            _ => throw new ChatException("This folder has other files in it. Choose a chat folder or an empty one."),
        };
        var place = new ChatPlace(folder, team);
        // A known chat that was moved keeps its place in the list. A folder that now holds another chat leaves the old one.
        var replaced = Chats.FirstOrDefault(c => c.Team == team) ?? Chats.FirstOrDefault(IsHere);
        return (this with { Chats = replaced is null ? [.. Chats, place] : Chats.Where(c => c == replaced || !IsHere(c)).Select(c => c == replaced ? place : c).ToList() }, place);

        bool IsHere(ChatPlace c) => string.Equals(c.Folder, folder, StringComparison.OrdinalIgnoreCase);
    }

    public Settings WithoutChat(ChatPlace place) => this with { Chats = Chats.Where(c => c != place).ToList() };

    /// <summary>The folder's name, with a number where an earlier chat has that title. Adding a chat changes no other title.</summary>
    public string TitleOf(ChatPlace place)
    {
        var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chat in Chats)
        {
            var name = NameOf(chat);
            var title = name;
            for (var number = 2; !titles.Add(title); number++) title = $"{name} ({number})";
            if (chat == place) return title;
        }
        return NameOf(place);
    }

    private static string NameOf(ChatPlace place) => Path.GetFileName(place.Folder) is { Length: > 0 } name ? name : place.Folder;

    public static string StatePathOf(ChatPlace place) =>
        Path.Combine(Home, $"state-{ShortHash(place.Team)}.db");

    public static Settings? Load()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) is { } raw && (raw.Chats ?? []).All(IsValid)
                ? Create(raw.Name ?? "", raw.Handle ?? "", raw.Chats) : throw Damaged();
        }
        catch (JsonException) { throw Damaged(); }

        static bool IsValid(ChatPlace? place) => place is { Folder: not null, Team: not null } && Path.IsPathFullyQualified(place.Folder) && TeamId.IsValid(place.Team);
        static ChatException Damaged() => new($"Settings are damaged: {FilePath}. Delete that file and start again.");
    }

    public void Save()
    {
        Directory.CreateDirectory(Home);
        WholeFile.Replace(FilePath, JsonSerializer.Serialize(this));
    }

    private static string ShortHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
}
