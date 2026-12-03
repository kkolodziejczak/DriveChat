using System.Globalization;

namespace DriveChat.Core;

public sealed record ScanResult(IReadOnlyList<SignedFile> Files, int Unreadable);

/// <summary>The OneDrive side: channels are folders, and every event is its own signed file that is never changed.</summary>
public sealed class SharedFolder(string root)
{
    private const int MaxFileBytes = 4 * 1024 * 1024;
    private const FileAttributes AlwaysKeepOnThisDevice = (FileAttributes)0x00080000;
    private readonly string channelsRoot = Path.Combine(root, "channels");
    private readonly string trustRoot = Path.Combine(root, "trust");
    private string TeamPath => Path.Combine(trustRoot, "team.txt");

    /// <summary>Creates the layout and asks OneDrive to keep new files on this PC.</summary>
    public void Prepare()
    {
        RequireAvailable();
        foreach (var path in new[] { channelsRoot, trustRoot })
        {
            Directory.CreateDirectory(path);
            File.SetAttributes(path, File.GetAttributes(path) | AlwaysKeepOnThisDevice);
        }
    }

    public void StartTeam(byte[] ownerKey)
    {
        Prepare();
        if (File.Exists(TeamPath)) throw new ChatException("This folder already has a team. Ask someone in it for an invite.");
        File.WriteAllText(TeamPath, IdentityKey.IdOf(ownerKey));
    }

    /// <summary>Which team the folder says it belongs to. Compare it with an invite before trusting it.</summary>
    public string? TeamId()
    {
        try { return File.Exists(TeamPath) ? File.ReadAllText(TeamPath).Trim() : null; }
        catch (IOException) { return null; } // not downloaded and offline
        catch (UnauthorizedAccessException) { return null; }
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
        if (!Names.IsValid(channel) || !Directory.Exists(Path.Combine(channelsRoot, channel)))
            throw new ChatException($"Channel '{channel}' does not exist. Channels: {string.Join(", ", Channels())}");
    }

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
        RequireAvailable();
        var trust = Unknown(trustRoot);
        var channels = Channels().SelectMany(c => Unknown(Path.Combine(channelsRoot, c))).DistinctBy(f => f.Id).ToList();

        // Opening a file is slow under OneDrive and virus scanners, so a first read of long history needs parallel reads.
        var trustFiles = Parallel(trust).Select(f => TryRead(f.Path, f.Id)).OfType<SignedFile>().ToList();
        var events = Parallel(channels)
            .Select(f => TryRead(f.Path, f.Id)).OfType<SignedFile>()
            .Where(f => ChatEvent.Parse(f.Payload)?.Team == team).ToList();
        return new ScanResult([.. trustFiles, .. events], trust.Count - trustFiles.Count + channels.Count - events.Count);

        static ParallelQuery<T> Parallel<T>(List<T> files) => files.AsParallel().WithDegreeOfParallelism(Math.Min(16, 2 * Environment.ProcessorCount));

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
        if (!Directory.Exists(root)) throw new ChatException($"Shared folder not found: {root}. Check that OneDrive is running.");
    }
}
