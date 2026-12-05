using DriveChat.Core;

namespace DriveChat.App;

/// <summary>The @name being typed before the cursor, the people it can mean, and putting the chosen one in.</summary>
public static class MentionTyping
{
    /// <param name="Start">Where the @ is.</param>
    /// <param name="Typed">What follows it, in lower case, as handles are.</param>
    public sealed record Query(int Start, string Typed);

    /// <summary>Null unless the cursor ends an @ that starts a word, as a mention does (not an e-mail address).</summary>
    public static Query? At(string text, int caret)
    {
        var start = caret;
        while (start > 0 && IsHandleChar(text[start - 1])) start--;
        var at = start - 1;
        if (at < 0 || text[at] != '@' || caret - start > 40) return null;
        if (at > 0 && (char.IsLetterOrDigit(text[at - 1]) || "_@./-".Contains(text[at - 1]))) return null;
        return new Query(at, text[start..caret].ToLowerInvariant());
    }

    private static bool IsHandleChar(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-';

    /// <summary>Approved people other than me whose handle starts with what was typed.</summary>
    public static IReadOnlyList<Person> Matching(Query query, IEnumerable<Person> people, string myHandle) =>
        people.Where(p => p.IsApproved && p.Handle != myHandle && p.Handle.StartsWith(query.Typed, StringComparison.Ordinal))
            .OrderBy(p => p.Handle, StringComparer.Ordinal).ToList();

    /// <returns>The text with "@handle " in place of what was typed, and the cursor after it.</returns>
    public static (string Text, int Caret) Insert(string text, Query query, int caret, string handle)
    {
        var mention = $"@{handle} ";
        return (text[..query.Start] + mention + text[caret..], query.Start + mention.Length);
    }
}
