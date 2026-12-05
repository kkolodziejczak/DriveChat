using System.Runtime.InteropServices;

namespace DriveChat.App;

/// <summary>One program for people and agents: without arguments the window, with them the command or the MCP server.</summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
        // Windows gives a window program no console. Agents pass their own pipes; a terminal has to be joined.
        if (GetStdHandle(StandardOutput) == 0) AttachConsole(ParentProcess);
        return DriveChat.Cli.Entry.Run(args).GetAwaiter().GetResult();
    }

    private const int StandardOutput = -11;
    private const int ParentProcess = -1;

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int handle);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
