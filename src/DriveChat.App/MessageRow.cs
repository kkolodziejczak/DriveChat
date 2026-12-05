using System.ComponentModel;
using System.Globalization;
using DriveChat.Core;

namespace DriveChat.App;

/// <summary>One message as the list shows it. Not a record: the list finds its rows by identity while they change.</summary>
/// <param name="original">The message this one answers, when this PC has it.</param>
public sealed class MessageRow(Message message, Message? original, bool isMine, bool mentionsMe) : INotifyPropertyChanged
{
    private bool isOpen;
    private bool isFlashing;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Message Message => message;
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

    /// <summary>Who wrote what this answers, and its first line; the list cuts it to one line.</summary>
    public string Quote => original is null ? "a message you don't have" : $"{original.SenderName}: {original.Text.Split('\n')[0].TrimEnd('\r')}";

    /// <summary>For a moment after a quote of it was clicked.</summary>
    public bool IsFlashing
    {
        get => isFlashing;
        set
        {
            isFlashing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFlashing)));
        }
    }

    /// <summary>Posts this one names that OneDrive has not brought yet.</summary>
    public int MissingBefore { get; init; }

    public string? Gap => MissingBefore switch
    {
        0 => null,
        1 => "1 earlier message is still on its way from OneDrive",
        var n => $"{n} earlier messages are still on their way from OneDrive",
    };

    public bool HasGap => Gap is not null;

    /// <summary>Only on my own messages.</summary>
    public Seen? Seen { get; init; }

    public string? SeenText => Seen switch
    {
        null or { By.Count: 0, NotYet.Count: 0 } => null,
        { NotYet.Count: 0 } => "Seen by everyone",
        { By.Count: 0 } => "Not seen yet",
        var s => $"Seen by {string.Join(", ", s.By)} · Not yet: {string.Join(", ", s.NotYet)}",
    };

    public bool HasSeen => SeenText is not null;
    public bool IsSeenByEveryone => Seen?.ByEveryone == true;

    // Read by screen readers as the row's name.
    public override string ToString() => $"{Message.SenderName}{(IsFromAgent ? ", agent" : "")}, {Time}: {Message.Text}";
}
