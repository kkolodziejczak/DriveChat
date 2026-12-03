using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DriveChat.App;

/// <summary>Shows the first lines of its text, as they wrap at the current width, until it is opened.</summary>
public sealed class ShortText : Decorator
{
    private const int Lines = 6;

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(ShortText), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private static readonly DependencyPropertyKey IsLongKey = DependencyProperty.RegisterReadOnly(
        nameof(IsLong), typeof(bool), typeof(ShortText), new PropertyMetadata(false));

    public static readonly DependencyProperty IsLongProperty = IsLongKey.DependencyProperty;

    public ShortText() => ClipToBounds = true;

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public bool IsLong => (bool)GetValue(IsLongProperty);

    private double Limit => Lines * TextElement.GetFontSize(this) * TextElement.GetFontFamily(this).LineSpacing;

    protected override Size MeasureOverride(Size constraint)
    {
        Child.Measure(new Size(constraint.Width, double.PositiveInfinity));
        var full = Child.DesiredSize;
        SetValue(IsLongKey, full.Height > Limit + 1);
        var isShortened = IsLong && !IsOpen;
        // The last line fades, so it is clear that more follows.
        OpacityMask = !isShortened ? null : new LinearGradientBrush(Colors.Black, Color.FromArgb(110, 0, 0, 0), new Point(0, Limit * (Lines - 1) / Lines), new Point(0, Limit))
        {
            MappingMode = BrushMappingMode.Absolute,
        };
        return new Size(full.Width, isShortened ? Limit : full.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child.Arrange(new Rect(0, 0, arrangeSize.Width, Math.Max(arrangeSize.Height, Child.DesiredSize.Height)));
        return arrangeSize;
    }
}
