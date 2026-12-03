using System.Globalization;

namespace DriveChat.Core;

public sealed record ScanResult(IReadOnlyList<StoredEvent> Events, int Unreadable);

/// <summary>The OneDrive side: channels are folders, and every event is its own file that is never changed.</summary>
public sealed class SharedFolder(string root)
{
    private const int MaxFileBytes = 256 * 1024;
    private const FileAttributes AlwaysKeepOnThisDevice = (FileAttributes)0x00080000;
    private readonly string channelsRoot = Path.Combine(root, "channels");

    /// <summary>Creates the layout and asks OneDrive to keep new files on this PC.</summary>
    public void Prepare()
    {
        RequireAvailable();
        Directory.CreateDirectory(channelsRoot);
        File.SetAttributes(channelsRoot, File.GetAttributes(channelsRoot) | AlwaysKeepOnThisDevice);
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

    public void Write(string channel, ChatEvent e)
    {
        RequireChannel(channel);
        var day = Path.Combine(channelsRoot, channel, e.SentAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(day);
        var final = Path.Combine(day, $"{e.Id}.json");
        var temporary = final + ".tmp"; // The rename publishes the whole message at once.
        File.WriteAllText(temporary, e.ToJson());
        File.Move(temporary, final, overwrite: false);
    }

    /// <summary>Reads files not known yet. Conflict copies are skipped, because their names are not plain ids.</summary>
    public ScanResult ReadUnknown(IReadOnlySet<Guid> known)
    {
        var unknown = new Dictionary<Guid, (string Channel, string Path)>();
        foreach (var channel in Channels())
        foreach (var path in Directory.EnumerateFiles(Path.Combine(channelsRoot, channel), "*.json", SearchOption.AllDirectories))
        {
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "D", out var id) && !known.Contains(id))
                unknown.TryAdd(id, (channel, path));
        }

        // Opening a file is slow under OneDrive and virus scanners, so a first read of long history needs parallel reads.
        var found = unknown.AsParallel().WithDegreeOfParallelism(Math.Min(16, 2 * Environment.ProcessorCount))
            .Select(f => (f.Value.Channel, Event: TryRead(f.Value.Path, f.Key)))
            .Where(f => f.Event is not null).Select(f => new StoredEvent(f.Channel, f.Event!)).ToList();
        return new ScanResult(found, unknown.Count - found.Count);
    }

    private static ChatEvent? TryRead(string path, Guid id)
    {
        try
        {
            return new FileInfo(path).Length > MaxFileBytes ? null : ChatEvent.Parse(File.ReadAllText(path), id);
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
