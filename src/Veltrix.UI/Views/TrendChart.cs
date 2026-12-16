namespace Veltrix.UI.Views;

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using ChartPath = Microsoft.UI.Xaml.Shapes.Path;

public sealed record TrendChartData(DateTimeOffset[] Times, double?[] Values, double Minimum, double Maximum,
    string LowerLabel, string UpperLabel, string TimeFormat, bool Stepped = false, string? Unit = null);

public sealed class TrendChart : Grid
{

    private readonly ChartPath _area;
    private readonly ChartPath _trace;
    private readonly ChartPath _guides;
    private readonly TextBlock _lower;
    private readonly TextBlock _upper;
    private readonly TextBlock _start;
    private readonly TextBlock _end;
    private readonly Canvas _plot = new();
    private readonly ToolTip _tooltip = new();
    private bool _compact;
    private bool _drawQueued;
    private TrendChartData? _data;
    private int _point = -1;

    public TrendChartData? Data
    {
        get => _data;
        set
        {
            if (ReferenceEquals(_data, value)) return;
            _data = value;
            QueueDraw();
        }
    }

    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            var visibility = value ? Visibility.Collapsed : Visibility.Visible;
            _lower.Visibility = _upper.Visibility = _start.Visibility = _end.Visibility = _guides.Visibility = visibility;
            ColumnSpacing = value ? 0 : 8;
            RowSpacing = value ? 0 : 5;
            _trace.StrokeThickness = value ? 1.5 : 2.25;
        }
    }

    public TrendChart()
    {
        var contrast = new AccessibilitySettings().HighContrast;
        var ui = new UISettings();
        var ink = new SolidColorBrush(contrast ? ui.UIElementColor(UIElementType.WindowText) : ColorHelper.FromArgb(255, 164, 153, 174));
        _trace = new ChartPath
        {
            Stroke = new SolidColorBrush(contrast ? ui.UIElementColor(UIElementType.Highlight) : ColorHelper.FromArgb(255, 174, 109, 238)),
            StrokeThickness = 2.25
        };
        _area = new ChartPath { Visibility = contrast ? Visibility.Collapsed : Visibility.Visible };
        _area.Fill = new LinearGradientBrush
        {
            StartPoint = new(0, 0), EndPoint = new(0, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = ColorHelper.FromArgb(86, 168, 85, 247) },
                new GradientStop { Offset = 1, Color = ColorHelper.FromArgb(8, 168, 85, 247) }
            }
        };
        _guides = new ChartPath { Stroke = ink, StrokeThickness = 1, Opacity = contrast ? 0.4 : 0.22 };
        _upper = new TextBlock { Foreground = ink, FontSize = 11 };
        _lower = new TextBlock { Foreground = ink, FontSize = 11, VerticalAlignment = VerticalAlignment.Bottom };
        _start = new TextBlock { Foreground = ink, FontSize = 11 };
        _end = new TextBlock { Foreground = ink, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnSpacing = 8;
        RowSpacing = 5;
        SetColumn(_plot, 1);
        SetRow(_start, 1);
        SetRow(_end, 1);
        SetColumn(_start, 1);
        SetColumn(_end, 1);
        _plot.Background = new SolidColorBrush(Colors.Transparent);
        _plot.Children.Add(_guides);
        _plot.Children.Add(_area);
        _plot.Children.Add(_trace);
        Children.Add(_upper);
        Children.Add(_lower);
        Children.Add(_plot);
        Children.Add(_start);
        Children.Add(_end);
        Loaded += (_, _) => QueueDraw();
        _plot.SizeChanged += (_, _) => QueueDraw();
        ToolTipService.SetToolTip(_plot, _tooltip);
        _plot.PointerMoved += (_, args) => UpdateTooltip(args.GetCurrentPoint(_plot).Position.X);
        _plot.PointerExited += (_, _) => { _tooltip.IsOpen = false; _point = -1; };
        Unloaded += (_, _) => _tooltip.IsOpen = false;
    }

    private void QueueDraw()
    {
        if (!IsLoaded || _drawQueued) return;
        _drawQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _drawQueued = false;
            if (IsLoaded) Draw();
        });
    }

    private void UpdateTooltip(double x)
    {
        if (Compact || Data is not { Times.Length: > 0 } data ||
            data.Times.Length != data.Values.Length || _plot.ActualWidth <= 6) return;
        var fraction = Math.Clamp((x - 3) / (_plot.ActualWidth - 6), 0, 1);
        var time = data.Times[0] + (data.Times[^1] - data.Times[0]) * fraction;
        var index = Array.BinarySearch(data.Times, time);
        if (index < 0)
        {
            index = Math.Min(~index, data.Times.Length - 1);
            if (index > 0 && time - data.Times[index - 1] < data.Times[index] - time) index--;
        }
        if (index == _point) return;
        _point = index;
        var value = data.Values[index] is double number ? $"{number:0.#}{data.Unit}" : "Not available";
        _tooltip.Content = $"{data.Times[index].ToLocalTime().ToString(data.TimeFormat)}   {value}";
    }

    private void Draw()
    {
        _point = -1;
        if (Data is not { Times.Length: > 0 } data || data.Times.Length != data.Values.Length ||
            !double.IsFinite(data.Minimum) || !double.IsFinite(data.Maximum))
        {
            _trace.Data = _area.Data = _guides.Data = null;
            _tooltip.IsOpen = false;
            _upper.Text = _lower.Text = _start.Text = _end.Text = "";
            return;
        }
        _upper.Text = data.UpperLabel;
        _lower.Text = data.LowerLabel;
        _start.Text = data.Times[0].ToLocalTime().ToString(data.TimeFormat);
        _end.Text = data.Times.Length > 1 ? data.Times[^1].ToLocalTime().ToString(data.TimeFormat) : "";
        var width = _plot.ActualWidth - 6;
        var height = _plot.ActualHeight - 6;
        if (width <= 0 || height <= 0) return;

        if (!Compact)
        {
            var guides = new GeometryGroup();
            for (var i = 0; i < 3; i++)
                guides.Children.Add(new LineGeometry { StartPoint = new(3, 3 + height * i / 2), EndPoint = new(width + 3, 3 + height * i / 2) });
            _guides.Data = guides;
        }
        var range = Math.Max(1, (data.Times[^1] - data.Times[0]).TotalSeconds);
        var scale = Math.Max(1, data.Maximum - data.Minimum);
        var points = new List<Point>();
        var traces = new GeometryGroup();
        var lines = new PathGeometry();
        var fills = new PathGeometry();
        void FinishSegment()
        {
            if (points.Count == 0) return;
            if (points.Count == 1)
                traces.Children.Add(new EllipseGeometry { Center = points[0], RadiusX = 2, RadiusY = 2 });
            else
            {
                var line = BuildSegment(points, data.Stepped);
                lines.Figures.Add(line);
                var area = BuildSegment(points, data.Stepped);
                area.Segments.Add(new LineSegment { Point = new(points[^1].X, height + 3) });
                area.Segments.Add(new LineSegment { Point = new(points[0].X, height + 3) });
                area.IsClosed = true;
                fills.Figures.Add(area);
            }
            points.Clear();
        }
        for (int i = 0; i < data.Values.Length; i++)
        {
            if (data.Values[i] is not double value || !double.IsFinite(value)) { FinishSegment(); continue; }
            points.Add(new(3 + (data.Times[i] - data.Times[0]).TotalSeconds / range * width,
                3 + (1 - Math.Clamp((value - data.Minimum) / scale, 0, 1)) * height));
        }
        FinishSegment();
        if (lines.Figures.Count > 0) traces.Children.Add(lines);
        _trace.Data = traces.Children.Count == 0 ? null : traces;
        _area.Data = fills.Figures.Count == 0 ? null : fills;
    }

    private static PathFigure BuildSegment(IReadOnlyList<Point> points, bool stepped)
    {
        var figure = new PathFigure { StartPoint = points[0], IsFilled = true };
        for (var i = 1; i < points.Count; i++)
        {
            var start = points[i - 1];
            var end = points[i];
            if (stepped)
            {
                figure.Segments.Add(new LineSegment { Point = new(end.X, start.Y) });
                figure.Segments.Add(new LineSegment { Point = end });
            }
            else
            {
                var midpoint = (start.X + end.X) / 2;
                figure.Segments.Add(new BezierSegment { Point1 = new(midpoint, start.Y), Point2 = new(midpoint, end.Y), Point3 = end });
            }
        }
        return figure;
    }
}
