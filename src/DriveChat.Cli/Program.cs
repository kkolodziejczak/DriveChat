using System.Text;
using DriveChat.Cli;
using DriveChat.Core;

Console.OutputEncoding = new UTF8Encoding(false);
Console.InputEncoding = new UTF8Encoding(false);

try
{
    if (args is ["mcp"]) await McpHost.Run();
    else Console.WriteLine(await Commands.Run(args, Console.In));
    return 0;
}
catch (Exception e) when (e is ChatException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
