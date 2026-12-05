using System.IO;

namespace DriveChat.App;

/// <summary>What people paste into their agents. Agents reach DriveChat through its MCP server, which runs this program by its path.</summary>
public static class AgentTexts
{
    public static string Skill => Text("SKILL.md").Replace("\n# DriveChat\n", $"\n# DriveChat\n\n{WhereItIs}\n");
    public static string Instructions => $"{Text("AGENTS-snippet.md").TrimEnd()}\n\n{WhereItIs}\n";
    public static string McpCommand => $"claude mcp add drivechat -- \"{Environment.ProcessPath}\" mcp";

    private static string WhereItIs => $"If the `drivechat` tools are missing, the owner adds the MCP server with `{McpCommand}`.";

    private static string Text(string file)
    {
        using var reader = new StreamReader(typeof(AgentTexts).Assembly.GetManifestResourceStream(file)!);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
