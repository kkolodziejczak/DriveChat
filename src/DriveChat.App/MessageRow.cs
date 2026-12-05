using System.ComponentModel;
using System.Globalization;
using DriveChat.Core;

namespace DriveChat.App;

/// <summary>One message as the list shows it. Not a record: the list finds its rows by identity while they change.</summary>
public sealed class MessageRow(Message message, string? replyToName, bool isMine, bool mentionsMe) : INotifyPropertyChanged
{
    private bool isOpen;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Message Message => message;
    public string? ReplyToName => replyToName;
    public bool IsMine => isMine;

    /// <summary>Changes with time: <see cref="NoticeTime"/> makes the list ask again.</summary>
    public bool CanEdit => isMine && message.CanBeEditedAt(DateTimeOffset.UtcNow);

    public void NoticeTime() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanEdit)));
    public bool MentionsMe => mentionsMe;

    /// <summary>A long message shows all its lines.</summary>
    public bool IsOpen
    {
        get => isOpen;
        set
        {
            isOpen = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    public string OpenLabel => IsOpen ? "Show less" : "Show more";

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
    public string ReplyLabel => $"Replying to {ReplyToName ?? "a message you don't have"}";

    // Read by screen readers as the row's name.
    public override string ToString() => $"{Message.SenderName}{(IsFromAgent ? ", agent" : "")}, {Time}: {Message.Text}";
}
