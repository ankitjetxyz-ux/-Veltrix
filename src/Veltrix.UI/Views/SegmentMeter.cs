namespace Veltrix.UI.Views;

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.ViewManagement;

public sealed class SegmentMeter : Grid
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(SegmentMeter), new PropertyMetadata(0d, UpdateValue));

    private readonly Rectangle[] _segments = new Rectangle[12];
    private readonly Brush _fill;
    private readonly Brush _track;

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public SegmentMeter()
    {
        Height = 5;
        ColumnSpacing = 2;
        var contrast = new AccessibilitySettings().HighContrast;
        var settings = new UISettings();
        _fill = new SolidColorBrush(contrast ? settings.UIElementColor(UIElementType.Highlight) : ColorHelper.FromArgb(255, 168, 112, 228));
        _track = new SolidColorBrush(contrast ? settings.UIElementColor(UIElementType.WindowText) : ColorHelper.FromArgb(100, 151, 127, 176));
        for (var index = 0; index < _segments.Length; index++)
        {
            ColumnDefinitions.Add(new());
            var segment = new Rectangle { Fill = _track, RadiusX = 2, RadiusY = 2 };
            SetColumn(segment, index);
            _segments[index] = segment;
            Children.Add(segment);
        }
    }

    private static void UpdateValue(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var meter = (SegmentMeter)sender;
        var active = (int)Math.Round(Math.Clamp(meter.Value, 0, 100) * meter._segments.Length / 100d);
        for (var index = 0; index < meter._segments.Length; index++)
            meter._segments[index].Fill = index < active ? meter._fill : meter._track;
    }
}
