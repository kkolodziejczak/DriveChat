using System.Text.Encodings.Web;
using System.Text.Json;

namespace DriveChat.Cli;

internal static class Json
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // Output goes to a console, so letters like "ż" stay readable.
    };

    public static string Of<T>(T value) => JsonSerializer.Serialize(value, Options);
}
