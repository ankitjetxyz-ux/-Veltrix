namespace Veltrix.UI.Views;

using Veltrix.Core.Models;
using Veltrix.UI.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

internal sealed class MediaCompanionWindow : Window
{
    private readonly MainViewModel _model;
    private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _track = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
    private readonly Button _previous = new() { Content = "Previous" };
    private readonly Button _play = new() { Content = "Play" };
    private readonly Button _next = new() { Content = "Next" };
    private readonly Button _mute = new() { Content = "Mute" };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, StepFrequency = 1, Width = 108 };
    private ApplicationExecution? _application;
    private bool _loading;

    public MediaCompanionWindow(MainViewModel model)
    {
        _model = model;
        Title = "Veltrix companion";
        SystemBackdrop = new DesktopAcrylicBackdrop();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
        }
        _title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _title.Height = 27;
        var content = new StackPanel { Spacing = 8, Padding = new Thickness(12) };
        content.Children.Add(_title);
        content.Children.Add(_track);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { _previous, _play, _next } });
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _volume, _mute } });
        Content = content;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(_title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_volume, "Application volume");
        _previous.Click += async (_, _) => await SendAsync("previous");
        _play.Click += async (_, _) => await SendAsync("playPause");
        _next.Click += async (_, _) => await SendAsync("next");
        _mute.Click += async (_, _) => await SendAsync(SystemControlIds.AppMute, _application?.Media?.Muted == "true" ? "false" : "true");
        _volume.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(async (_, _) =>
        {
            await CommitVolumeAsync();
        }), true);
        _volume.KeyUp += async (_, _) => await CommitVolumeAsync();
    }

    public void ShowFor(ApplicationExecution application, WindowId anchor)
    {
        Update(application);
        var area = DisplayArea.GetFromWindowId(anchor, DisplayAreaFallback.Nearest)?.WorkArea;
        if (area is RectInt32 bounds)
        {
            AppWindow.MoveAndResize(new(bounds.X + Math.Max(0, bounds.Width - 322),
                bounds.Y + Math.Max(0, bounds.Height - 215), Math.Min(300, bounds.Width), Math.Min(195, bounds.Height)));
        }
        AppWindow.Show(activateWindow: false);
    }

    public void Update(ApplicationExecution application)
    {
        if (application.Media is not { } media) return;
        _loading = true;
        _application = application;
        _title.Text = application.Application.Name;
        _track.Text = string.Join(" · ", new[] { media.Title, media.Artist }.Where(text => !string.IsNullOrWhiteSpace(text)));
        _track.Visibility = _track.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _previous.IsEnabled = media.CanPrevious;
        _play.IsEnabled = media.CanPlayPause;
        _next.IsEnabled = media.CanNext;
        _play.Content = media.IsPlaying ? "Pause" : "Play";
        _volume.IsEnabled = int.TryParse(media.Volume, out var volume);
        if (_volume.IsEnabled && !_volume.FocusState.Equals(FocusState.Pointer)) _volume.Value = volume;
        _mute.IsEnabled = media.Muted is not null;
        _mute.Content = media.Muted == "true" ? "Unmute" : "Mute";
        _loading = false;
    }

    private Task CommitVolumeAsync() => !_loading && _volume.IsEnabled &&
        ((int)_volume.Value).ToString(System.Globalization.CultureInfo.InvariantCulture) is { } value &&
        value != _application?.Media?.Volume ? SendAsync(SystemControlIds.AppVolume, value) : Task.CompletedTask;

    private Task SendAsync(string control, string value = "") => _application is { } app
        ? _model.SendCompanionActionAsync(new(app.Application.Id, app.SessionId, control, value)) : Task.CompletedTask;
}

