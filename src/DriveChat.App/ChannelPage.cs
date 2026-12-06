using DriveChat.Core;

namespace DriveChat.App;

/// <summary>
/// The part of a channel the window shows: its latest <see cref="Size"/> messages, or, once older ones were loaded,
/// everything from the oldest loaded one on, so new messages add to it.
/// </summary>
public sealed record ChannelPage(IReadOnlyList<Message> Shown, bool HasOlder)
{
    public const int Size = 20;

    /// <param name="from">The oldest loaded message; null shows the latest page.</param>
    public static ChannelPage Of(IReadOnlyList<Message> channel, Guid? from)
    {
        var start = Start(channel, from);
        return new(channel.Skip(start).ToList(), start > 0);
    }

    /// <summary>The <paramref name="from"/> that shows <see cref="Size"/> more.</summary>
    public static Guid? Older(IReadOnlyList<Message> channel, Guid? from) =>
        channel.Count == 0 ? from : channel[Math.Max(0, Start(channel, from) - Size)].Id;

    private static int Start(IReadOnlyList<Message> channel, Guid? from)
    {
        var latest = Math.Max(0, channel.Count - Size);
        var loaded = from is { } id ? IndexOf(channel, id) : -1;
        return loaded >= 0 ? Math.Min(loaded, latest) : latest; // a message no longer there shows the latest page
    }

    private static int IndexOf(IReadOnlyList<Message> channel, Guid id)
    {
        for (var i = 0; i < channel.Count; i++) if (channel[i].Id == id) return i;
        return -1;
    }
}
