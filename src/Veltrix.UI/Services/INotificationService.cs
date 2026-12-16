namespace Veltrix.UI.Services;

/// <summary>
/// Service for showing notifications to the user.
/// </summary>
public interface INotificationService
{
    void ShowInfo(string title, string message);
    void ShowSuccess(string title, string message);
    void ShowWarning(string title, string message);
    void ShowError(string title, string message);
    void ShowActionRequired(string title, string message, string actionText, Action action);
}