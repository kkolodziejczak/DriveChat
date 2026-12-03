using DriveChat.Core;

namespace DriveChat.App;

/// <summary>One line of the sidebar. ToString is read by screen readers as its name.</summary>
public abstract record SidebarRow(ChatPlace Place)
{
    public abstract bool CanOpen { get; }
}

/// <summary>The chat's heading. Opens only when there are no channels to open instead.</summary>
public sealed record ChatRow(ChatPlace Place, string Title, bool IsReady) : SidebarRow(Place)
{
    public override bool CanOpen => !IsReady;
    public override string ToString() => IsReady ? Title : $"{Title}, not open";
}

public sealed record ChannelRow(ChatPlace Place, string Name, int Unread) : SidebarRow(Place)
{
    public override bool CanOpen => true;
    public bool HasUnread => Unread > 0;
    public override string ToString() => HasUnread ? $"{Name}, {Unread} unread" : Name;
}

public sealed record NewChannelRow(ChatPlace Place, string Title) : SidebarRow(Place)
{
    public override bool CanOpen => false;
    public string Label => $"New channel in {Title}";
    public override string ToString() => Label;
}
