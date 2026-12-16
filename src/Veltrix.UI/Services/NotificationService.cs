namespace Veltrix.UI.Services;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Extensions.Logging;
using System.Threading.Tasks;

/// <summary>
/// Implementation using WinUI InfoBar and ContentDialog.
/// </summary>
public sealed class NotificationService : INotificationService
{
    private readonly ILogger<NotificationService> _logger;
    private XamlRoot? _xamlRoot;
    internal event Action<InfoBarSeverity, string, string>? NotificationRaised;

    public NotificationService(ILogger<NotificationService> logger)
    {
        _logger = logger;
    }

    public void SetXamlRoot(XamlRoot xamlRoot)
    {
        _xamlRoot = xamlRoot;
    }

    public void ShowInfo(string title, string message)
    {
        ShowNotification(InfoBarSeverity.Informational, title, message);
    }

    public void ShowSuccess(string title, string message)
    {
        ShowNotification(InfoBarSeverity.Success, title, message);
    }

    public void ShowWarning(string title, string message)
    {
        ShowNotification(InfoBarSeverity.Warning, title, message);
    }

    public void ShowError(string title, string message)
    {
        ShowNotification(InfoBarSeverity.Error, title, message);
    }

    public void ShowActionRequired(string title, string message, string actionText, Action action)
    {
        if (_xamlRoot == null)
        {
            _logger.LogWarning("XamlRoot not set, cannot show action dialog");
            return;
        }

        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = actionText,
            CloseButtonText = "Dismiss",
            XamlRoot = _xamlRoot,
            DefaultButton = ContentDialogButton.Primary
        };

        _ = dialog.ShowAsync().AsTask().ContinueWith(t =>
        {
            if (t.Result == ContentDialogResult.Primary)
            {
                action();
            }
        });
    }

    private void ShowNotification(InfoBarSeverity severity, string title, string message)
    {
        if (_xamlRoot == null)
        {
            _logger.LogDebug("XamlRoot not set, logging instead: {Title} - {Message}", title, message);
            return;
        }

        NotificationRaised?.Invoke(severity, title, message);
    }
}
