namespace Veltrix.Service.Monitoring;

using Veltrix.Core.Models;

internal sealed record ControlReading(string? Value, string Identity, object? Native = null,
    IReadOnlyDictionary<string, string>? Samples = null)
{
    public bool Matches(string value) => Value == value;

    public bool DiffersFrom(ControlReading previous)
    {
        if (Samples is not null && previous.Samples is not null)
            return Samples.Any(sample => previous.Samples.TryGetValue(sample.Key, out var old) && sample.Value != old);
        return Identity == previous.Identity && Value != previous.Value;
    }
}

internal interface IApplicationControlProvider
{
    bool Handles(string id);
    IEnumerable<SystemControl> Describe(DiscoveredApplication? app, WindowsApplications.Foreground? foreground);
    ControlReading? Read(string id, WindowsApplications.Foreground target, PowerSource source);
    void Write(string id, string value, ControlReading expected, WindowsApplications.Foreground target,
        PowerSource source, Func<bool> current);
}

