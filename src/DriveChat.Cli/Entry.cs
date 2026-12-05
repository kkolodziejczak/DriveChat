using System.Text;
using DriveChat.Core;

namespace DriveChat.Cli;

/// <summary>The command and the MCP server, for DriveChat.exe started with arguments.</summary>
public static class Entry
{
    public static async Task<int> Run(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        try
        {
            if (args is ["mcp"]) await McpHost.Run();
            else Console.WriteLine(await Commands.Run(args, Console.In));
            return 0;
        }
        catch (Exception e) when (ChatException.IsShown(e))
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
