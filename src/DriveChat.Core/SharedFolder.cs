using System.Globalization;

namespace DriveChat.Core;

public enum FolderContents { Missing, Empty, Chat, Other }

public sealed record ScanResult(IReadOnlyList<SignedFile> Files, int Unreadable);

/// <summary>The OneDrive side: channels are folders, and every event is its own signed file that is never changed.</summary>
public sealed class SharedFolder(string root)
{
    public const string FirstChannel = "general";

    private const int MaxFileBytes = 256 * 1024;
    private const FileAttributes AlwaysKeepOnThisDevice = (FileAttributes)0x00080000;
    private readonly string channelsRoot = Path.Combine(root, "channels");
    private readonly string trustRoot = Path.Combine(root, "trust");
    private string TeamPath => Path.Combine(trustRoot, "team.txt");

    public FolderContents Contents()
    {
        if (!Directory.Exists(root)) return FolderContents.Missing;
        if (Directory.Exists(trustRoot) || Directory.Exists(channelsRoot)) return FolderContents.Chat;
        // Windows and OneDrive put hidden files such as desktop.ini into folders.
        return new DirectoryInfo(root).EnumerateFileSystemInfos().All(f => f.Attributes.HasFlag(FileAttributes.Hidden)) ? FolderContents.Empty : FolderContents.Other;
    }

    /// <summary>Sets up the file structure. Returns the new chat's team id.</summary>
    public string StartChat(IdentityKey founder)
    {
        RequireAvailable();
        Directory.CreateDirectory(trustRoot);
        Directory.CreateDirectory(Path.Combine(channelsRoot, FirstChannel));
        var team = TeamId.New(founder);
        using (var writer = new StreamWriter(new FileStream(TeamPath, FileMode.CreateNew))) writer.Write(team);
        return team;
    }

    /// <summary>Null while the file is not downloaded completely.</summary>
    public string? FindTeam()
    {
        try { return File.Exists(TeamPath) && File.ReadAllText(TeamPath).Trim() is var id && TeamId.IsValid(id) ? id : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Asks OneDrive to keep this chat's files on this PC, so they can be read offline.</summary>
    public void KeepOnThisDevice()
    {
        foreach (var path in new[] { channelsRoot, trustRoot })
            if (Directory.Exists(path)) File.SetAttributes(path, File.GetAttributes(path) | AlwaysKeepOnThisDevice);
    }

    public void RequireTeam(string team)
    {
        RequireAvailable();
        if (FindTeam() is { } found && found != team)
            throw new ChatException($"{root} now holds a different chat than the one you added. If that is right, remove it in Settings and add it again.");
    }

    public IReadOnlyList<string> Channels()
    {
        RequireAvailable();
        return !Directory.Exists(channelsRoot) ? [] : new DirectoryInfo(channelsRoot).EnumerateDirectories()
            .Select(d => d.Name).Where(Names.IsValid).Order(StringComparer.Ordinal).ToList();
    }

    public void CreateChannel(string name)
    {
        RequireAvailable();
        Directory.CreateDirectory(Path.Combine(channelsRoot, Names.Require(name, "channel name")));
    }

    public void RequireChannel(string channel)
    {
        RequireAvailable();
        if (!HasChannel(channel)) throw new ChatException($"Channel '{channel}' does not exist. Channels: {string.Join(", ", Channels())}");
    }

    public bool HasChannel(string channel) => Names.IsValid(channel) && Directory.Exists(Path.Combine(channelsRoot, channel));

    public void WriteEvent(SignedFile file, ChatEvent content)
    {
        RequireChannel(content.Channel);
        Write(file, Path.Combine(channelsRoot, content.Channel, content.SentAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
    }

    public void WriteTrust(SignedFile file)
    {
        RequireAvailable();
        Write(file, trustRoot);
    }

    private static void Write(SignedFile file, string directory)
    {
        Directory.CreateDirectory(directory);
        var final = Path.Combine(directory, $"{file.Id}.json");
        var temporary = final + ".tmp"; // The rename publishes the whole message at once.
        File.WriteAllText(temporary, file.ToJson());
        File.Move(temporary, final, overwrite: false);
    }

    /// <summary>Reads files not known yet. Conflict copies are skipped, because their names are not plain ids.</summary>
    public ScanResult ReadUnknown(IReadOnlySet<Guid> known, string team)
    {
        RequireTeam(team);
        var trust = Unknown(trustRoot);
        var events = Channels().SelectMany(c => Unknown(Path.Combine(channelsRoot, c))).DistinctBy(f => f.Id).ToList();

        // Opening a file is slow under OneDrive and virus scanners, so a first read of long history needs parallel reads.
        var files = trust.Select(f => (f.Id, f.Path, IsTrust: true)).Concat(events.Select(f => (f.Id, f.Path, IsTrust: false)))
            .AsParallel().WithDegreeOfParallelism(Math.Min(16, 2 * Environment.ProcessorCount))
            .Select(f => (File: TryRead(f.Path, f.Id), f.IsTrust))
            .Select(f => (f.File, At: f.File is null ? null : f.IsTrust ? TimeOfStatement(f.File) : TimeOfEvent(f.File)))
            .Where(f => f.At is not null).Select(f => (File: f.File!, f.At)).ToList();
        return new ScanResult([.. files.OrderBy(f => f.At).ThenBy(f => f.File.Id).Select(f => f.File)], trust.Count + events.Count - files.Count);

        DateTimeOffset? TimeOfStatement(SignedFile file) => Statement.Parse(file.Payload) is { } s && s.Team == team ? s.At : null;
        DateTimeOffset? TimeOfEvent(SignedFile file) => ChatEvent.Parse(file.Payload) is { } e && e.Team == team ? e.SentAt : null;

        List<(Guid Id, string Path)> Unknown(string directory)
        {
            var found = new List<(Guid, string)>();
            if (!Directory.Exists(directory)) return found;
            foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "D", out var id) && !known.Contains(id)) found.Add((id, path));
            return found;
        }
    }

    private static SignedFile? TryRead(string path, Guid id)
    {
        try
        {
            return new FileInfo(path).Length > MaxFileBytes ? null : SignedFile.Verify(File.ReadAllText(path), id);
        }
        // Not downloaded yet, or locked by OneDrive: the caller counts it and the next scan tries again.
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private void RequireAvailable()
    {
        if (!Directory.Exists(root)) throw new ChatException($"Chat folder not found: {root}. Check that OneDrive is running. If the folder moved, add the chat again from its new place.");
    }
}
