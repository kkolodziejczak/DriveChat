using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DriveChat.Core;

/// <summary>A chat this PC uses. Its team id pins the founder's key, so the folder cannot be swapped for another chat.</summary>
public sealed record ChatPlace(string Folder, string Team)
{
    /// <summary>How agents name the chat. Unlike its title, it never passes to another chat.</summary>
    [JsonIgnore] public string Id => Settings.ShortHash(Team);
}

/// <summary>The problems with the name and the folder, and otherwise what will happen.</summary>
public sealed record JoinCheck(string? NameProblem, string? FolderProblem, string? Outcome)
{
    public bool CanContinue => NameProblem is null && FolderProblem is null;
}

/// <summary>Who uses this PC, and in which chats.</summary>
public sealed record Settings(string Name, IReadOnlyList<ChatPlace> Chats)
{
    [JsonIgnore] public string Handle => Names.HandleOf(Name);

    public static string Home => Environment.GetEnvironmentVariable("DRIVECHAT_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveChat");

    private static string FilePath => Path.Combine(Home, "settings.json");

    private static string KeyPath => Path.Combine(Home, "key.bin");

    /// <summary>This person's key, which only this Windows user can open. Never a different one than before: a new key would be a stranger in every chat.</summary>
    public static IdentityKey OpenKey()
    {
        if (!File.Exists(KeyPath))
        {
            if (Load() is { Chats.Count: > 0 }) throw NoKey();
            using var fresh = IdentityKey.New();
            Directory.CreateDirectory(Home);
            WholeFile.Create(KeyPath, Protected(fresh)); // keeps the key of a program that was faster
        }
        try { return IdentityKey.Of(ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(KeyPath)), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { throw NoKey(); }

        static ChatException NoKey() => new($"Your DriveChat key is missing or cannot be opened: {KeyPath}. To use your key file, delete {FilePath} and start DriveChat again.");
    }

    private static string Protected(IdentityKey key) =>
        Convert.ToBase64String(ProtectedData.Protect(key.Export(), null, DataProtectionScope.CurrentUser));

    private sealed record KeyFile(byte[] Key, string Settings);

    /// <summary>Puts the key and these settings into one file for another PC. Whoever has the file can write as this person.</summary>
    public void SaveKeyFile(string path)
    {
        if (FinalPath.Of(Path.GetDirectoryName(Path.GetFullPath(path))!) is { } destination && Chats.Any(c => FinalPath.Of(c.Folder) is { } chat && FinalPath.IsWithin(destination, chat)))
            throw new ChatException("Everyone in the chat can read that folder. Save the key file somewhere else.");
        using var key = OpenKey();
        var portable = this with { Chats = Chats.Select(c => c with { Folder = Portable(c.Folder) }).ToList() };
        WholeFile.Replace(path, JsonSerializer.Serialize(new KeyFile(key.Export(), JsonSerializer.Serialize(portable))));
    }

    /// <summary>Sets up this PC like the one that saved the file. A key that was here is kept aside.</summary>
    public static Settings UseKeyFile(string path)
    {
        if (File.Exists(FilePath)) throw new ChatException("DriveChat is already set up on this PC.");
        if (new FileInfo(path).Length > MaxKeyFileBytes) throw NoKeyFile();
        try
        {
            if (JsonSerializer.Deserialize<KeyFile>(File.ReadAllText(path)) is not { Key: not null, Settings: not null } file || Parse(file.Settings) is not { } settings) throw NoKeyFile();
            using var key = IdentityKey.Of(file.Key);
            Directory.CreateDirectory(Home);
            // A copy, so key.bin is never missing and another program may be reading it.
            if (File.Exists(KeyPath)) File.Copy(KeyPath, Path.Combine(Home, $"key-{Guid.NewGuid():N}.bin"));
            WholeFile.Replace(KeyPath, Protected(key));
            settings.Save();
            return settings;
        }
        catch (Exception e) when (e is JsonException or CryptographicException) { throw NoKeyFile(); }

        static ChatException NoKeyFile() => new("This is not a DriveChat key file, or it is damaged.");
    }

    private const int MaxKeyFileBytes = 1024 * 1024;

    // Synced folders usually lie in the user's folder, whose name differs between PCs.
    private const string UserFolder = "%USERPROFILE%";
    private static string ThisUserFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string Portable(string folder) =>
        folder.StartsWith(ThisUserFolder + '\\', StringComparison.OrdinalIgnoreCase) ? UserFolder + folder[ThisUserFolder.Length..] : folder;

    private static string Local(string folder) =>
        folder.StartsWith(UserFolder + '\\', StringComparison.Ordinal) ? ThisUserFolder + folder[UserFolder.Length..] : folder;

    public static Settings Create(string name, IReadOnlyList<ChatPlace>? chats = null) =>
        Names.ProblemWithPersonName(name) is { } problem ? throw new ChatException(problem) : new Settings(name, chats ?? []);

    /// <summary>What joining or starting the chat in this folder under this name would do. Writes nothing to the folder.</summary>
    public static JoinCheck Check(string name, string folder)
    {
        var nameProblem = Names.ProblemWithPersonName(name);
        try
        {
            var (_, shared, team) = Open(folder);
            if (team is null) return new JoinCheck(nameProblem, null, "Starts a new chat here");
            nameProblem ??= NameProblemIn(shared.ReadTrust(team), name, ExistingKeyId);
            return new JoinCheck(nameProblem, null, $"Joins the chat {NameOf(folder)}");
        }
        catch (Exception e) when (ChatException.IsShown(e)) { return new JoinCheck(nameProblem, e.Message, null); }
    }

    /// <summary>Without a key yet, this PC is nobody in any chat, and checking makes none.</summary>
    private static string? ExistingKeyId()
    {
        if (!File.Exists(KeyPath)) return null;
        using var key = OpenKey();
        return key.Id;
    }

    /// <summary>Refuses a new name that someone else has, or waits for, in one of the chats.</summary>
    public void RequireFreeName()
    {
        foreach (var chat in Chats)
        {
            var shared = new SharedFolder(chat.Folder);
            if (shared.FindTeam() == chat.Team && NameProblemIn(shared.ReadTrust(chat.Team), Name, ExistingKeyId) is { } problem) throw new ChatException(problem);
        }
    }

    /// <summary>
    /// Someone else has the name, or another key waits for it: two of them could each be approved on another PC before
    /// the folder syncs. The key is opened only when the name is in use.
    /// </summary>
    private static string? NameProblemIn(Trust trust, string name, Func<string?> myKeyId)
    {
        var handle = Names.HandleOf(name);
        if (trust.IsTaken(handle)) return trust.IsTakenFor(myKeyId(), handle) ? NameTaken(name) : null;
        if (!trust.OthersAsking(null, handle).Any()) return null;
        var mine = myKeyId();
        // An approved key keeps its name in this chat, so it never asks for this one here.
        return (mine is null || trust.ApprovedAs(mine) is null) && trust.OthersAsking(mine, handle).Any()
            ? $"Someone already waits to join this chat as {name}. If that is you on another PC, save a key file there in Settings and use it here. Otherwise choose another name."
            : null;
    }

    private static string NameTaken(string name) => $"{name} is already in this chat. Choose another name.";

    /// <summary>Adds the chat in this folder, or starts one there when it is empty and <paramref name="startNew"/> is set. A chat that moved gets its new folder.</summary>
    public (Settings Settings, ChatPlace Chat) WithChat(string folder, IdentityKey key, bool startNew)
    {
        (folder, var shared, var found) = Open(folder);
        if (found is null && !startNew) throw new ChatException("This folder is empty. Start a new chat there, or wait until your cloud storage has synced the chat.");
        if (found is not null && NameProblemIn(shared.ReadTrust(found), Name, () => key.Id) is { } problem) throw new ChatException(problem);
        var team = found ?? shared.StartChat(key);
        var place = new ChatPlace(folder, team);
        // A known chat that was moved keeps its place in the list. A folder that now holds another chat leaves the old one.
        var replaced = Chats.FirstOrDefault(c => c.Team == team) ?? Chats.FirstOrDefault(IsHere);
        return (this with { Chats = replaced is null ? [.. Chats, place] : Chats.Where(c => c == replaced || !IsHere(c)).Select(c => c == replaced ? place : c).ToList() }, place);

        bool IsHere(ChatPlace c) => string.Equals(c.Folder, folder, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The chat folder, and its chat unless it is empty.</summary>
    private static (string Folder, SharedFolder Shared, string? Team) Open(string folder)
    {
        folder = Normal(folder) ?? throw new ChatException("Enter the full path of the chat folder.");
        var shared = new SharedFolder(folder);
        return shared.Contents() switch
        {
            FolderContents.Chat => (folder, shared, shared.FindTeam() ?? throw new ChatException("This chat is still downloading. Try again when your cloud storage has finished syncing.")),
            FolderContents.Empty => (folder, shared, null),
            FolderContents.Missing => throw new ChatException($"Folder not found: {folder}"),
            _ => throw new ChatException("This folder has other files in it. Choose a chat folder or an empty one."),
        };
    }

    public Settings WithoutChat(ChatPlace place) => this with { Chats = Chats.Where(c => c != place).ToList() };

    /// <summary>The folder's name, with a number where an earlier chat has that title. Adding a chat changes no other title.</summary>
    public string TitleOf(ChatPlace place)
    {
        var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chat in Chats)
        {
            var name = NameOf(chat.Folder);
            var title = name;
            for (var number = 2; !titles.Add(title); number++) title = $"{name} ({number})";
            if (chat == place) return title;
        }
        return NameOf(place.Folder);
    }

    private static string NameOf(string folder) => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder;

    public static string StatePathOf(ChatPlace place) =>
        Path.Combine(Home, $"state-{place.Id}.db");

    public static Settings? Load() => !File.Exists(FilePath) ? null
        : Parse(File.ReadAllText(FilePath)) ?? throw new ChatException($"Settings are damaged: {FilePath}. Delete that file and start again.");

    /// <summary>Null when the text is damaged.</summary>
    private static Settings? Parse(string json)
    {
        try
        {
            if (JsonSerializer.Deserialize<Settings>(json) is not { Name: not null } raw || Names.ProblemWithPersonName(raw.Name) is not null) return null;
            var chats = (raw.Chats ?? []).Select(c => c is { Folder: not null, Team: not null } && TeamId.IsValid(c.Team) && Normal(Local(c.Folder)) is { } folder
                ? c with { Folder = folder } : null).ToList();
            return chats.All(c => c is not null) ? new Settings(raw.Name, chats.OfType<ChatPlace>().ToList()) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>One spelling of a full folder path, or null when it is not one.</summary>
    private static string? Normal(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
        catch (ArgumentException) { return null; } // a character no path can have
    }

    public void Save()
    {
        Directory.CreateDirectory(Home);
        WholeFile.Replace(FilePath, JsonSerializer.Serialize(this));
    }

    internal static string ShortHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
}
