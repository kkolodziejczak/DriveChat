using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DriveChat.Core;

/// <summary>Channel names and handles share one safe format. A handle is a person's name in lowercase.</summary>
public static partial class Names
{
    public static bool IsValid(string name) => Format().IsMatch(name) && !ReservedByWindows().IsMatch(name);

    public static string HandleOf(string personName) => personName.ToLowerInvariant();

    /// <summary>What a handle looks like on screen, where I, l and 1, and O and 0, are hard to tell apart.</summary>
    public static string LookOf(string handle) => handle.Replace('i', 'l').Replace('1', 'l').Replace('0', 'o');

    /// <summary>Why this cannot be a person's name, or null when it can.</summary>
    public static string? ProblemWithPersonName(string name) =>
        Ascii.IsValid(name) && IsValid(HandleOf(name)) ? null
        : name.Length == 0 ? "Enter your name."
        : name.Length > 40 ? "Use up to 40 characters."
        : ReservedByWindows().IsMatch(HandleOf(name)) ? "Windows reserves this name. Choose another one."
        : name[0] == '-' ? "Start with a letter or number."
        : "Use letters a–z (Lukasz, not Łukasz), numbers and dashes. No spaces.";

    public static string Require(string name, string what) => IsValid(name)
        ? name
        : throw new ChatException($"'{name}' is not a valid {what}. Use up to 40 lowercase letters, numbers and dashes, starting with a letter or number.");

    public static IReadOnlySet<string> MentionsIn(string text) =>
        Mention().Matches(text).Select(m => m.Groups[1].Value.ToLowerInvariant()).ToHashSet();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,39}\z")]
    private static partial Regex Format();

    [GeneratedRegex(@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])\z")]
    private static partial Regex ReservedByWindows();

    [GeneratedRegex(@"(?<![\w@./-])@([a-z0-9][a-z0-9-]{0,39})(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Mention();
}

/// <summary>A problem the person or agent can act on; its message is shown as is.</summary>
public sealed class ChatException(string message) : Exception(message)
{
    /// <summary>Problems that are shown as a message; anything else is a bug and may crash.</summary>
    public static bool IsShown(Exception e) =>
        e is ChatException or IOException or UnauthorizedAccessException or SqliteException or CryptographicException;
}
