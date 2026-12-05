namespace DriveChat.App;

/// <summary>The window, or, started by an agent as `DriveChat.exe mcp`, the MCP server over the agent's own pipes.</summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (DriveChat.Cli.McpHost.Start(args) is { } exitCode) return exitCode;
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
