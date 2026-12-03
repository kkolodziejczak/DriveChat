namespace DriveChat.Core;

/// <summary>Finds a team's shared folder in this PC's OneDrive, so people don't have to look for it.</summary>
public static class TeamFolders
{
    private const int MaxDepth = 3;

    public static string? Find(string team, IEnumerable<string>? roots = null) =>
        (roots ?? OneDriveRoots()).SelectMany(r => Candidates(r, MaxDepth)).FirstOrDefault(f => new SharedFolder(f).TeamId() == team);

    private static IEnumerable<string> OneDriveRoots() =>
        new[] { "OneDriveCommercial", "OneDriveConsumer", "OneDrive" }.Select(Environment.GetEnvironmentVariable)
            .OfType<string>().Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Candidates(string folder, int depth)
    {
        yield return folder;
        if (depth == 0) yield break;
        var options = new EnumerationOptions { IgnoreInaccessible = true }; // also skips hidden and system folders
        foreach (var child in Directory.EnumerateDirectories(folder, "*", options))
        foreach (var candidate in Candidates(child, depth - 1))
            yield return candidate;
    }
}
