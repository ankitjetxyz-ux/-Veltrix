namespace Veltrix.Service.Monitoring;

using System.Diagnostics;
using System.Text.Json;
using Veltrix.Core.Models;

internal sealed class ApplicationCategoryRegistry
{
    private static readonly Lazy<IReadOnlyDictionary<string, ActivityType>> Entries = new(Load);
    private (int Id, DateTimeOffset Start, ActivityType Category)? _lastMetadata;

    public ActivityType Identify(string processName, int processId, DateTimeOffset started)
    {
        if (Entries.Value.TryGetValue(Normalize(processName), out var category))
            return category;
        if (processId <= 0) return ActivityType.Unknown;
        if (_lastMetadata is { } cached && cached.Id == processId && cached.Start == started)
            return cached.Category;

        category = ActivityType.Unknown;
        try
        {
            using var process = Process.GetProcessById(processId);
            var product = process.MainModule?.FileVersionInfo.ProductName;
            if (!string.IsNullOrWhiteSpace(product) && Entries.Value.TryGetValue(Normalize(product), out var result))
                category = result;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Protected processes and exited foreground processes may not expose metadata.
        }

        _lastMetadata = (processId, started, category);
        return category;
    }

    private static IReadOnlyDictionary<string, ActivityType> Load()
    {
        using var stream = typeof(ApplicationCategoryRegistry).Assembly
            .GetManifestResourceStream("Veltrix.ApplicationCategories.json")
            ?? throw new InvalidOperationException("The application category registry is missing.");
        var groups = JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream) ?? new();
        var entries = new Dictionary<string, ActivityType>(StringComparer.OrdinalIgnoreCase);
        foreach (var (group, aliases) in groups)
        {
            if (!Enum.TryParse<ActivityType>(group, out var category)) continue;
            foreach (var alias in aliases)
                entries.TryAdd(Normalize(alias), category);
        }
        return entries;
    }

    internal static string Normalize(string name)
    {
        name = name.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return string.Concat(name.Where(character => char.IsLetterOrDigit(character) || character == '+'));
    }
}
