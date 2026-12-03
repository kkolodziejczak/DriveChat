using DriveChat.Core;

namespace DriveChat.Cli;

/// <summary>One command line in, one JSON text out.</summary>
public static class Commands
{
    public const string Help = """
        drivechat setup --folder <path> --name <name> --handle <handle>
        drivechat whoami
        drivechat people
        drivechat channels
        drivechat create-channel <name>
        drivechat read [--channel <name>] [--new] [--mentions] [--limit <n>]     (default limit 50: the newest, or with --new the oldest)
        drivechat wait [--channel <name>] [--timeout <seconds>]                  (default 300; prints [] on timeout)
        drivechat search <text> [--channel <name>] [--limit <n>]
        drivechat send <channel> <text|->                                        ("-" reads the text from standard input)
        drivechat reply <message-id> <text|->
        drivechat edit <message-id> <text|->
        drivechat delete <message-id>
        drivechat mark-read <message-id>...                                      (prints only the ids this call marked)
        drivechat mcp                                                            (MCP server over standard input/output)

        Commands act as the agent. Add --as human to act as the person.
        """;

    public static async Task<string> Run(string[] args, TextReader input)
    {
        if (args is [] or ["help"] or ["--help"]) return Help;
        var line = new CommandLine(args);
        if (line.Command == "setup")
        {
            var settings = Settings.Create(line.Required("--folder"), line.Required("--name"), line.Required("--handle"));
            line.RequireNothingElse(0);
            settings.Save();
            return Json.Of(settings);
        }

        using var chat = OpenChat();
        var via = line.Option("--as") switch
        {
            null or "agent" => Via.Agent,
            "human" => Via.Human,
            var other => throw new ChatException($"--as must be agent or human, not '{other}'."),
        };
        switch (line.Command)
        {
            case "whoami": line.RequireNothingElse(0); return Json.Of(chat.Me);
            case "people": line.RequireNothingElse(0); return Json.Of(chat.People());
            case "channels": line.RequireNothingElse(0); return Json.Of(chat.Channels());
            case "create-channel":
                line.RequireNothingElse(1);
                chat.CreateChannel(line.Positional(0));
                return Json.Of(chat.Channels());
            case "read":
            {
                var (channel, onlyNew, onlyMentions, limit) = (line.Option("--channel"), line.Flag("--new"), line.Flag("--mentions"), line.Number("--limit", 50));
                line.RequireNothingElse(0);
                return Json.Of(chat.Select(via, channel, onlyNew, onlyMentions, limit));
            }
            case "wait":
            {
                var (channel, seconds) = (line.Option("--channel"), line.Number("--timeout", 300));
                line.RequireNothingElse(0);
                return Json.Of(await chat.WaitForNew(via, channel, TimeSpan.FromSeconds(seconds)));
            }
            case "search":
            {
                var (channel, limit) = (line.Option("--channel"), line.Number("--limit", 50));
                line.RequireNothingElse(1);
                return Json.Of(chat.Search(via, line.Positional(0), channel).TakeLast(limit));
            }
            case "send": line.RequireNothingElse(2); return Json.Of(chat.Send(via, line.Positional(0), Text(1)));
            case "reply": line.RequireNothingElse(2); return Json.Of(chat.Reply(via, line.Id(0), Text(1)));
            case "edit": line.RequireNothingElse(2); return Json.Of(chat.Edit(via, line.Id(0), Text(1)));
            case "delete":
                line.RequireNothingElse(1);
                chat.Delete(via, line.Id(0));
                return Json.Of(new { deleted = line.Id(0) });
            case "mark-read": return Json.Of(chat.MarkRead(via, line.AllIds()));
            default: throw new ChatException($"Unknown command '{line.Command}'.\n{Help}");
        }

        string Text(int index) => line.Positional(index) is var text && text == "-" ? input.ReadToEnd() : text;
    }

    public static Chat OpenChat() => new(LoadSettings(), IdentityKey.OfThisPc(Settings.KeyName));

    private static Settings LoadSettings() => Settings.Load()
        ?? throw new ChatException("DriveChat is not set up. Open the DriveChat window, or run: drivechat setup --folder <path> --name <name> --handle <handle>");

    public static IEnumerable<Message> Select(this Chat chat, Via via, string? channel, bool onlyNew, bool onlyMentions, int limit)
    {
        var messages = onlyNew ? chat.ReadNew(via, channel) : via == Via.Agent ? chat.ReadTrusted(channel) : chat.Read(channel);
        var chosen = messages.Where(m => !onlyMentions || m.Mentions(chat.Me.Handle));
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

    public IReadOnlyList<Guid> AllIds() => Values.Count > 0 ? Values.Select(ParseId).ToList() : throw new ChatException("Give at least one message id.");

    public void RequireNothingElse(int positionals)
    {
        if (rest.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal)) is { } unknown) throw new ChatException($"Unknown option '{unknown}'.\n{Commands.Help}");
        if (Values.Count != positionals) throw new ChatException($"'{Command}' needs {positionals} value(s), got {Values.Count}. Put text in quotes.\n{Commands.Help}");
    }

    private static Guid ParseId(string raw) => Guid.TryParse(raw, out var id) ? id : throw new ChatException($"'{raw}' is not a message id.");
}
