using DriveChat.Core;

namespace DriveChat.Cli;

/// <summary>One command line in, one JSON text out.</summary>
public static class Commands
{
    public const string Help = """
        drivechat setup --name <name> --handle <handle>
        drivechat add-chat <folder> [--new]                       (joins the chat in the folder; --new starts one in an empty folder)
        drivechat remove-chat <chat>                              (only from this PC; the shared folder stays)
        drivechat chats                                           (status and channels of every chat)
        drivechat people [--chat <chat>]
        drivechat create-channel <name> [--chat <chat>]
        drivechat read [--chat <chat>] [--channel <name>] [--new] [--mentions] [--limit <n>]
                                                                  (default limit 50: the newest, or with --new the oldest)
        drivechat wait [--chat <chat>] [--channel <name>] [--timeout <seconds>]
                                                                  (default 300; prints [] on timeout)
        drivechat search <text> [--chat <chat>] [--channel <name>] [--limit <n>]
        drivechat send <channel> <text|-> [--chat <chat>]         ("-" reads the text from standard input)
        drivechat reply <message-id> <text|->
        drivechat edit <message-id> <text|->
        drivechat delete <message-id>
        drivechat mark-read <message-id>...                       (prints only the ids this call marked)
        drivechat mcp                                             (MCP server over standard input/output)

        Commands act as the agent. Add --as human to act as the person.
        Without --chat, reading covers every chat you are approved in.
        """;

    public static async Task<string> Run(string[] args, TextReader input)
    {
        if (args is [] or ["help"] or ["--help"]) return Help;
        var line = new CommandLine(args);
        switch (line.Command)
        {
            case "setup":
            {
                var (name, handle) = (line.Required("--name"), line.Required("--handle"));
                line.RequireNothingElse(0);
                var settings = Settings.Create(name, handle, Settings.Load()?.Chats);
                settings.Save();
                return Json.Of(settings);
            }
            case "add-chat":
            {
                var startNew = line.Flag("--new");
                line.RequireNothingElse(1);
                return Json.Of(AddChat(line.Positional(0), startNew));
            }
            case "remove-chat":
            {
                line.RequireNothingElse(1);
                var settings = LoadSettings();
                var place = settings.Chats.FirstOrDefault(c => string.Equals(settings.TitleOf(c), line.Positional(0), StringComparison.OrdinalIgnoreCase))
                    ?? throw new ChatException($"There is no chat '{line.Positional(0)}'.");
                settings.WithoutChat(place).Save();
                return Json.Of(new { removed = place.Folder });
            }
        }

        using var chats = OpenChats();
        var via = line.Option("--as") switch
        {
            null or "agent" => Via.Agent,
            "human" => Via.Human,
            var other => throw new ChatException($"--as must be agent or human, not '{other}'."),
        };
        var chat = line.Command is "chats" or "reply" or "edit" or "delete" or "mark-read" ? null : line.Option("--chat");
        switch (line.Command)
        {
            case "chats": line.RequireNothingElse(0); return Json.Of(chats.Summaries());
            case "people": line.RequireNothingElse(0); return Json.Of(chats.OneChat(chat).People());
            case "create-channel":
                line.RequireNothingElse(1);
                chats.OneChat(chat).CreateChannel(line.Positional(0));
                return Json.Of(chats.OneChat(chat).Channels());
            case "read":
            {
                var (channel, onlyNew, onlyMentions, limit) = (line.Option("--channel"), line.Flag("--new"), line.Flag("--mentions"), line.Number("--limit", 50));
                line.RequireNothingElse(0);
                return Json.Of(chats.Select(via, chat, channel, onlyNew, onlyMentions, limit));
            }
            case "wait":
            {
                var (channel, seconds) = (line.Option("--channel"), line.Number("--timeout", 300));
                line.RequireNothingElse(0);
                return Json.Of(await chats.WaitForNew(via, chat, channel, TimeSpan.FromSeconds(seconds)));
            }
            case "search":
            {
                var (channel, limit) = (line.Option("--channel"), line.Number("--limit", 50));
                line.RequireNothingElse(1);
                return Json.Of(chats.Read(chat, channel, (c, ch) => c.Search(line.Positional(0), ch)).TakeLast(limit));
            }
            case "send":
                line.RequireNothingElse(2);
                return Json.Of(chats.ForChannel(chat, line.Positional(0)).Send(via, line.Positional(0), Text(1)));
            case "reply": line.RequireNothingElse(2); return Json.Of(chats.WithMessage(line.Id(0)).Reply(via, line.Id(0), Text(1)));
            case "edit": line.RequireNothingElse(2); return Json.Of(chats.WithMessage(line.Id(0)).Edit(via, line.Id(0), Text(1)));
            case "delete":
                line.RequireNothingElse(1);
                chats.WithMessage(line.Id(0)).Delete(via, line.Id(0));
                return Json.Of(new { deleted = line.Id(0) });
            case "mark-read": return Json.Of(chats.MarkRead(via, line.AllIds()));
            default: throw new ChatException($"Unknown command '{line.Command}'.\n{Help}");
        }

        string Text(int index) => line.Positional(index) is var text && text == "-" ? input.ReadToEnd() : text;
    }

    public static ChatList OpenChats() => new(LoadSettings());

    private static Settings LoadSettings() => Settings.Load()
        ?? throw new ChatException("DriveChat is not set up. Open the DriveChat window, or run: drivechat setup --name <name> --handle <handle>");

    private static ChatSummary AddChat(string folder, bool startNew)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ChatException("Enter the path of the chat folder.");
        using var key = Settings.OpenKey();
        var (settings, added) = LoadSettings().WithChat(Path.GetFullPath(folder), key, startNew);
        settings.Save();
        using var chats = new ChatList(settings);
        chats.At(added).AskToJoin();
        return chats.Summaries()[settings.Chats.ToList().IndexOf(added)];
    }

    public static Chat OneChat(this ChatList chats, string? title) => title is not null ? chats.Named(title)
        : chats.All is [var only] ? only
        : chats.All.Count == 0 ? throw new ChatException("No chat is added yet.") : throw new ChatException($"Name the chat: {string.Join(", ", chats.All.Select(c => c.Title))}");

    public static IEnumerable<Message> Select(this ChatList chats, Via via, string? chat, string? channel, bool onlyNew, bool onlyMentions, int limit)
    {
        var chosen = chats.Read(chat, channel, (c, ch) =>
        {
            var messages = onlyNew ? c.ReadNew(via, ch) : c.Read(ch);
            return onlyMentions && c.Me() is { } me ? messages.Where(m => m.Mentions(me.Handle)).ToList() : messages;
        });
        // Oldest first for new messages, so a backlog is worked through in order instead of skipped.
        return onlyNew ? chosen.Take(limit) : chosen.TakeLast(limit);
    }
}

/// <summary>The command, then options and positional values in any order. "--" ends the options.</summary>
internal sealed class CommandLine(string[] args)
{
    private readonly List<string> rest = [.. args.Skip(1).TakeWhile(a => a != "--")];
    private readonly List<string> literal = [.. args.Skip(1).SkipWhile(a => a != "--").Skip(1)];

    public string Command { get; } = args[0];

    private List<string> Values => [.. rest, .. literal];

    public bool Flag(string name) => rest.Remove(name);

    public string? Option(string name)
    {
        var at = rest.IndexOf(name);
        if (at < 0) return null;
        if (at + 1 >= rest.Count) throw new ChatException($"{name} needs a value.");
        var value = rest[at + 1];
        rest.RemoveRange(at, 2);
        return value;
    }

    public string Required(string name) => Option(name) ?? throw new ChatException($"{name} is missing.\n{Commands.Help}");

    public int Number(string name, int otherwise) => Option(name) is not { } raw ? otherwise
        : int.TryParse(raw, out var n) && n is > 0 and <= 86_400 ? n : throw new ChatException($"{name} must be a number from 1 to 86400.");

    public string Positional(int index) => Values[index];

    public Guid Id(int index) => ParseId(Values[index]);

    public IReadOnlyList<Guid> AllIds() => Values.Count > 0 ? Values.Select(ParseId).Distinct().ToList() : throw new ChatException("Give at least one message id.");

    public void RequireNothingElse(int positionals)
    {
        if (rest.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal)) is { } unknown) throw new ChatException($"Unknown option '{unknown}'.\n{Commands.Help}");
        if (Values.Count != positionals) throw new ChatException($"'{Command}' needs {positionals} value(s), got {Values.Count}. Put text in quotes.\n{Commands.Help}");
    }

    private static Guid ParseId(string raw) => Guid.TryParse(raw, out var id) ? id : throw new ChatException($"'{raw}' is not a message id.");
}
