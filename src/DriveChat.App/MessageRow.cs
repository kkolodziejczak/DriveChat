using System.Globalization;
using DriveChat.Core;

namespace DriveChat.App;

/// <summary>One message as the list shows it.</summary>
public sealed record MessageRow(Message Message, string? ReplyToName, bool IsMine, bool MentionsMe)
{
    public string Time
    {
        get
        {
            var local = Message.SentAt.ToLocalTime();
            return local.ToString(local.Date == DateTime.Today ? "HH:mm" : "d MMM yyyy HH:mm", CultureInfo.InvariantCulture)
                + (Message.EditedVia switch { null => "", Via.Agent => " (edited by agent)", _ => " (edited)" });
        }
    }

    public bool IsFromAgent => Message.Via == Via.Agent;
    public bool IsReply => Message.ReplyTo is not null;
    public string ReplyLabel => $"Replying to {ReplyToName ?? "a deleted message"}";

    // Read by screen readers as the row's name.
    public override string ToString() => $"{Message.SenderName}{(IsFromAgent ? ", agent" : "")}, {Time}: {Message.Text}";
}

public sealed record ChannelRow(string Name, int Unread)
{
    public bool HasUnread => Unread > 0;
    public override string ToString() => HasUnread ? $"{Name}, {Unread} unread" : Name;
}
