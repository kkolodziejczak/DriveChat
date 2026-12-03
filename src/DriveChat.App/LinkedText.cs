using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace DriveChat.App;

/// <summary>Fills a TextBlock with message text whose web links can be clicked. Other link types stay plain text.</summary>
public static partial class LinkedText
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(LinkedText), new PropertyMetadata("", (block, e) => Fill((TextBlock)block, (string)e.NewValue)));

    public static string GetText(DependencyObject target) => (string)target.GetValue(TextProperty);
    public static void SetText(DependencyObject target, string value) => target.SetValue(TextProperty, value);

    private static void Fill(TextBlock block, string text)
    {
        block.Inlines.Clear();
        var at = 0;
        foreach (Match match in WebLink().Matches(text))
        {
            var shown = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '"', '\'');
            if (!Uri.TryCreate(shown, UriKind.Absolute, out var uri)) continue;
            block.Inlines.Add(new Run(text[at..match.Index]));
            var link = new Hyperlink(new Run(shown)) { NavigateUri = uri, ToolTip = uri.AbsoluteUri };
            link.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            block.Inlines.Add(link);
            at = match.Index + shown.Length;
        }
        block.Inlines.Add(new Run(text[at..]));
    }

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebLink();
}
