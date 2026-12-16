namespace Veltrix.UI.Views;

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;
using Shape = Microsoft.UI.Xaml.Shapes.Path;

public sealed class DeviceIcon : Grid
{
    private static readonly Dictionary<string, (string Body, string Detail)> Art = new()
    {
        ["CPU"] = ("M 10,10 H 30 V 30 H 10 Z", "M 14,14 H 26 V 26 H 14 Z M 3,13 H 10 M 3,19 H 10 M 3,26 H 10 M 30,13 H 37 M 30,19 H 37 M 30,26 H 37 M 14,3 V 10 M 20,3 V 10 M 26,3 V 10 M 14,30 V 37 M 20,30 V 37 M 26,30 V 37"),
        ["GPU"] = ("M 5,12 H 35 V 29 H 5 Z", "M 3,8 V 31 M 9,29 V 33 H 29 V 29 M 14,16 A 4,4 0 1 1 14,24 A 4,4 0 1 1 14,16 M 26,16 A 4,4 0 1 1 26,24 A 4,4 0 1 1 26,16"),
        ["Memory"] = ("M 4,13 H 36 V 28 H 4 Z", "M 9,17 H 15 V 22 H 9 Z M 17,17 H 23 V 22 H 17 Z M 25,17 H 31 V 22 H 25 Z M 9,28 V 31 M 14,28 V 31 M 24,28 V 31 M 29,28 V 31"),
        ["Battery"] = ("M 5,13 H 33 V 28 H 5 Z", "M 33,18 H 36 V 23 H 33 M 10,17 V 24 M 15,17 V 24 M 20,17 V 24 M 25,17 V 24"),
        ["Display"] = ("M 5,8 H 35 V 28 H 5 Z", "M 8,24 L 23,11 M 20,28 V 34 M 13,34 H 27"),
        ["Audio"] = ("M 7,15 H 14 L 24,8 V 32 L 14,25 H 7 Z", "M 28,14 Q 34,20 28,26 M 32,10 Q 41,20 32,30"),
        ["Cooling"] = ("M 20,5 A 15,15 0 1 1 20,35 A 15,15 0 1 1 20,5", "M 20,16 Q 35,6 31,19 Q 28,23 24,21 Q 31,34 19,32 Q 15,29 19,24 Q 7,28 8,18 Q 12,13 17,17 M 17,20 A 3,3 0 1 0 23,20 A 3,3 0 1 0 17,20"),
        ["Sharing"] = ("M 5,8 H 35 V 32 H 5 Z", "M 7,14 H 33 M 20,14 V 31 M 9,11 H 11 M 14,11 H 16"),
        ["Protection"] = ("M 9,17 H 31 V 34 H 9 Z", "M 13,17 V 12 A 7,7 0 0 1 27,12 V 17 M 20,23 V 28"),
        ["Power"] = ("M 21,5 L 10,22 H 18 L 16,35 L 31,16 H 23 Z", "M 20,11 L 15,19 H 21"),
        ["Settings"] = ("M 5,9 H 35 V 31 H 5 Z", "M 9,15 H 30 M 9,20 H 30 M 9,25 H 30 M 14,12 V 18 M 25,17 V 23 M 18,22 V 28"),
        ["Diagnostics"] = ("M 8,6 H 32 V 34 H 8 Z", "M 12,23 H 16 L 19,15 L 22,25 L 25,21 H 29 M 13,11 H 27"),
        ["Files"] = ("M 5,11 H 16 L 19,15 H 35 V 32 H 5 Z", "M 8,18 H 32 M 11,26 H 24"),
        ["Applications"] = ("M 5,8 H 35 V 32 H 5 Z", "M 7,14 H 33 M 9,11 H 11 M 14,11 H 16 M 10,20 H 18 V 27 H 10 Z M 22,20 H 30 V 27 H 22 Z")
    };

    public string Kind
    {
        get;
        set { field = value; Draw(value); }
    } = "Applications";

    private void Draw(string kind)
    {
        var art = Art.GetValueOrDefault(kind, Art["Files"]);
        var accessibility = new AccessibilitySettings();
        var ink = accessibility.HighContrast ? new UISettings().UIElementColor(UIElementType.WindowText) : ColorHelper.FromArgb(255, 239, 224, 255);
        var fill = accessibility.HighContrast ? new SolidColorBrush(new UISettings().UIElementColor(UIElementType.Window)) : null;
        var brush = new SolidColorBrush(ink);
        var layer = new Canvas { Width = 40, Height = 40 };
        var body = ReadPath(art.Body);
        body.Fill = (Brush?)fill ?? new LinearGradientBrush
        {
            StartPoint = new(0.12, 0),
            EndPoint = new(0.84, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = ColorHelper.FromArgb(255, 164, 128, 206) },
                new GradientStop { Offset = 0.48, Color = ColorHelper.FromArgb(255, 99, 70, 148) },
                new GradientStop { Offset = 1, Color = ColorHelper.FromArgb(255, 42, 28, 73) }
            }
        };
        body.Stroke = brush;
        body.StrokeThickness = 1;
        var details = ReadPath(art.Detail);
        details.Stroke = brush;
        details.StrokeThickness = 1.6;
        details.StrokeLineJoin = PenLineJoin.Round;
        layer.Children.Add(body);
        layer.Children.Add(details);
        Children.Clear();
        Children.Add(new Viewbox { Child = layer });
    }

    private static Shape ReadPath(string data) => (Shape)XamlReader.Load(
        $"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{data}' />");
}
