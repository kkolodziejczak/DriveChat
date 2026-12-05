using System.Globalization;

namespace DriveChat.Core;

public enum FolderContents { Missing, Empty, Chat, Other }

public sealed record ScanResult(IReadOnlyList<SignedFile> Files, int Unreadable);

/// <summary>The shared side: channels are folders, and every event is its own signed file that is never changed.</summary>
public sealed class SharedFolder(string root)
{
    public const string FirstChannel = "general";

    private const int MaxFileBytes = 256 * 1024;
    private const FileAttributes OnlineOnly = (FileAttributes)0x00100000;
    private const FileAttributes AlwaysKeepOnThisDevice = (FileAttributes)0x00080000;
    private readonly string channelsRoot = Path.Combine(root, "channels");
    private readonly string trustRoot = Path.Combine(root, "trust");
    private readonly string seenRoot = Path.Combine(root, "seen");
    private string TeamPath => Path.Combine(trustRoot, "team.txt");

    public FolderContents Contents()
    {
        if (!Directory.Exists(root)) return FolderContents.Missing;
        if (File.Exists(TeamPath)) return FolderContents.Chat;
        // Windows and sync apps put hidden files such as desktop.ini into folders.
        var visible = new DirectoryInfo(root).EnumerateFileSystemInfos().Where(f => !f.Attributes.HasFlag(FileAttributes.Hidden)).Select(f => f.FullName).ToList();
        return visible.Count == 0 ? FolderContents.Empty
            : visible.All(p => p == trustRoot || p == channelsRoot || p == seenRoot) ? FolderContents.Chat // still downloading
            : FolderContents.Other;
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

    /// <summary>Asks the sync app, through Windows, to keep this chat's files on this PC, so they can be read offline.</summary>
    public void KeepOnThisDevice()
    {
        foreach (var path in new[] { channelsRoot, trustRoot })
            if (Directory.Exists(path)) File.SetAttributes(path, (File.GetAttributes(path) & ~OnlineOnly) | AlwaysKeepOnThisDevice);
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
            .Select(d => d.Name.ToLowerInvariant()).Where(Names.IsValid).Order(StringComparer.Ordinal).ToList(); // Windows finds folders in any case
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

    /// <summary>Replaces the signer's receipt for the channel.</summary>
    public void WriteSeen(SignedFile file, SeenUpTo content)
    {
        RequireChannel(content.Channel);
        var directory = Path.Combine(seenRoot, content.Channel);
        Directory.CreateDirectory(directory);
        WholeFile.Replace(Path.Combine(directory, $"{file.KeyId}.json"), file.ToJson());
    }

    /// <summary>Every receipt for the channel, the sync app's conflict copies too; a receipt being written is skipped until the next read.</summary>
    public IReadOnlyList<(SignedFile File, SeenUpTo Content)> ReadSeen(string team, string channel)
    {
        var directory = Path.Combine(seenRoot, channel);
        if (!Names.IsValid(channel) || !Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory, "*.json").Select(path =>
            {
                try { return new FileInfo(path).Length > MaxFileBytes ? null : SignedFile.VerifyReplaceable(File.ReadAllText(path)); }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            })
            .Select(file => (File: file, Content: file is null ? null : SeenUpTo.Parse(file.Payload)))
            .Where(r => r.Content is { } c && c.Team == team && c.Channel == channel)
            .Select(r => (r.File!, r.Content!)).ToList();
    }

    private static void Write(SignedFile file, string directory)
    {
        Directory.CreateDirectory(directory);
        WholeFile.Create(Path.Combine(directory, $"{file.Id}.json"), file.ToJson());
    }

    /// <summary>Who is in the chat, for a PC that has not joined yet.</summary>
    public Trust ReadTrust(string team) => new(team, ReadUnknown(new HashSet<Guid>(), team, onlyTrust: true).Files
        .Select(f => new SignedStatement(f.Id, f.KeyId, Statement.Parse(f.Payload)!)));

    /// <summary>Reads files not known yet. Conflict copies are skipped, because their names are not plain ids.</summary>
    public ScanResult ReadUnknown(IReadOnlySet<Guid> known, string team, bool onlyTrust = false)
    {
        RequireTeam(team);
        var locked = 0;
        var trust = Unknown(trustRoot).ToList();
        var events = onlyTrust ? [] : Channels().SelectMany(c => Unknown(Path.Combine(channelsRoot, c))).ToList();

        // Opening a file is slow under sync apps and virus scanners, so a first read of long history needs parallel reads.
        var files = trust.Select(f => (f.Id, f.Path, IsTrust: true)).Concat(events.Select(f => (f.Id, f.Path, IsTrust: false)))
            .AsParallel().WithDegreeOfParallelism(Math.Min(16, 2 * Environment.ProcessorCount))
            .Select(f => (File: TryRead(f.Path, f.Id), f.IsTrust))
            .Select(f => (f.File, At: f.File is null ? null : f.IsTrust ? TimeOfStatement(f.File) : TimeOfEvent(f.File)))
            .Where(f => f.At is not null).Select(f => (File: f.File!, f.At)).AsEnumerable()
            .DistinctBy(f => f.File.Id).ToList(); // only now, because one of two copies may be broken
        var found = trust.Concat(events).DistinctBy(f => f.Id).Count();
        return new ScanResult([.. files.OrderBy(f => f.At).ThenBy(f => f.File.Id).Select(f => f.File)], found - files.Count + locked);

        DateTimeOffset? TimeOfStatement(SignedFile file) => Statement.Parse(file.Payload) is { } s && s.Team == team ? s.At : null;
        DateTimeOffset? TimeOfEvent(SignedFile file) => ChatEvent.Parse(file.Payload) is { } e && e.Team == team ? e.SentAt : null;

        IEnumerable<(Guid Id, string Path)> Unknown(string directory)
        {
            if (!Directory.Exists(directory)) return [];
            try
            {
                var here = Directory.EnumerateFiles(directory, "*.json")
                    .Where(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "D", out var id) && !known.Contains(id))
                    .Select(path => (Guid.Parse(Path.GetFileNameWithoutExtension(path)), path)).ToList();
                return [.. here, .. Directory.GetDirectories(directory).SelectMany(Unknown)];
            }
            catch (UnauthorizedAccessException)
            {
                locked++;
                return [];
            }
        }
    }

    private static SignedFile? TryRead(string path, Guid id)
    {
        try
        {
            return new FileInfo(path).Length > MaxFileBytes ? null : SignedFile.Verify(File.ReadAllText(path), id);
        }
        // Not downloaded yet, or locked by the sync app: the caller counts it and the next scan tries again.
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private void RequireAvailable()
    {
        if (!Directory.Exists(root)) throw new ChatException($"Chat folder not found: {root}. Check that your cloud storage app is running. If the folder moved, add the chat again from its new place.");
    }
}
