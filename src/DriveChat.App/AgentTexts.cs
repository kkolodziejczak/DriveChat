using System.IO;

namespace DriveChat.App;

/// <summary>What people paste into their agents. It names the command by its path, because nothing is installed.</summary>
public static class AgentTexts
{
    private static string Command => Path.Combine(AppContext.BaseDirectory, "Cli", "drivechat.exe");

    public static string Skill => Text("SKILL.md").Replace("\n# DriveChat\n", $"\n# DriveChat\n\n{WhereItIs}\n");
    public static string Instructions => $"{Text("AGENTS-snippet.md").TrimEnd()}\n\n{WhereItIs}\n";
    public static string McpCommand => $"claude mcp add drivechat -- \"{Command}\" mcp";

    private static string WhereItIs => $"`drivechat` stands for the program `{Command}`; run it by that path.";

    private static string Text(string file)
    {
        using var reader = new StreamReader(typeof(AgentTexts).Assembly.GetManifestResourceStream(file)!);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
