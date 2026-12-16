namespace Veltrix.UI.ViewModels;

using Veltrix.Core.Models;
using Veltrix.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;

/// <summary>
/// View model for activity history page.
/// </summary>
public sealed partial class ActivityViewModel : ObservableObject
{
    private readonly IIpcClient _ipcClient;
    private readonly ILogger<ActivityViewModel> _logger;
    private CancellationTokenSource? _load;
    private bool _visible;

    [ObservableProperty]
    private ObservableCollection<AuditEntry> _activityHistory = new();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _historyStatus = "";

    [ObservableProperty]
    private DateTimeOffset? _filterSince;

    private static readonly ActivityType[] ActivityTypes = Enum.GetValues<ActivityType>();
    public string[] ActivityOptions { get; } = ["All", .. ActivityTypes.Select(type => type.ToString())];

    [ObservableProperty]
    private int _activityFilterIndex;

    public ActivityViewModel(IIpcClient ipcClient, ILogger<ActivityViewModel> logger)
    {
        _ipcClient = ipcClient;
        _logger = logger;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        _load?.Cancel();
        using var load = new CancellationTokenSource();
        _load = load;
        IsLoading = true;
        HistoryStatus = "Loading activity history…";
        var filter = ActivityFilterIndex > 0 && ActivityFilterIndex <= ActivityTypes.Length
            ? ActivityTypes[ActivityFilterIndex - 1]
            : (ActivityType?)null;
        try
        {
            var entries = await _ipcClient.GetAuditAsync(FilterSince, 200, load.Token, filter);
            if (load.IsCancellationRequested) return;
            ActivityHistory.Clear();
            foreach (var entry in entries)
            {
                if (filter is null || entry.ActivityType == filter)
                {
                    ActivityHistory.Add(entry);
                }
            }
            HistoryStatus = ActivityHistory.Count == 0 ? "No recorded decisions match this view." : "";
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (load.IsCancellationRequested) return;
            _logger.LogError(ex, "Failed to load activity history");
            HistoryStatus = ActivityHistory.Count == 0 ? ex.Message : $"Showing the last loaded history. {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_load, load)) { _load = null; IsLoading = false; }
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        await LoadAsync();
    }

    public async Task InitializeAsync()
    {
        _visible = true;
        await LoadAsync();
    }

    public void Leave()
    {
        _visible = false;
        _load?.Cancel();
    }

    partial void OnFilterSinceChanged(DateTimeOffset? value) { if (_visible) _ = LoadAsync(); }
    partial void OnActivityFilterIndexChanged(int value) { if (_visible) _ = LoadAsync(); }
}
