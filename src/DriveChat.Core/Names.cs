using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DriveChat.Core;

/// <summary>Channel names and handles share one safe format, because both become file names.</summary>
public static partial class Names
{
    public static bool IsValid(string name) => Format().IsMatch(name) && !ReservedByWindows().IsMatch(name);

    /// <summary>No line breaks, control or text-direction characters, which could disguise who asks to join.</summary>
    public static bool IsPlainText(string text) => text.EnumerateRunes().All(r => Rune.GetUnicodeCategory(r) is not
        (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));

    public static bool IsPersonName(string text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 80 && IsPlainText(text);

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
