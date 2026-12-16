namespace Veltrix.Core.Capabilities;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;

/// <summary>
/// Registry for managing all system capabilities.
/// </summary>
public sealed class CapabilityRegistry : ICapabilityRegistry
{
    private readonly Dictionary<string, ICapability> _capabilities = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<CapabilityRegistry> _logger;

    public CapabilityRegistry(ILogger<CapabilityRegistry> logger)
    {
        _logger = logger;
    }

    public T? GetCapability<T>() where T : class, ICapability
    {
        var typeName = typeof(T).Name;
        return _capabilities.TryGetValue(typeName, out var cap) ? cap as T : null;
    }

    public ICapability? GetCapability(string id)
    {
        return _capabilities.TryGetValue(id, out var cap) ? cap : null;
    }

    public IReadOnlyList<ICapability> GetAllCapabilities()
    {
        return _capabilities.Values.ToList();
    }

    public IReadOnlyList<T> GetCapabilities<T>() where T : class, ICapability
    {
        return _capabilities.Values.OfType<T>().ToList();
    }

    public void Register(ICapability capability)
    {
        if (capability == null) throw new ArgumentNullException(nameof(capability));
        var id = capability.Id;
        if (_capabilities.ContainsKey(id))
        {
            _logger.LogWarning("Capability {Id} already registered, replacing", id);
        }
        _capabilities[id] = capability;
        _logger.LogDebug("Registered capability: {Id} ({Name})", id, capability.Name);
    }

    public bool Unregister(string id)
    {
        return _capabilities.Remove(id);
    }

    public async Task RefreshAllAsync(CancellationToken cancellationToken = default)
    {
        var tasks = _capabilities.Values.Select(c => c.RefreshAvailabilityAsync(cancellationToken));
        await Task.WhenAll(tasks);
        _logger.LogDebug("Refreshed availability for {Count} capabilities", _capabilities.Count);
    }

    public CapabilityRegistryReport GenerateReport()
    {
        var entries = _capabilities.Values.Select(c => new CapabilityReportEntry(
            c.Id,
            c.Name,
            c.Availability,
            null,
            c.GetReport().Metadata
        )).ToList();

        var supported = entries.Count(e => e.Availability == CapabilityAvailability.Supported);
        var unavailable = entries.Count(e => e.Availability == CapabilityAvailability.Unavailable);
        var notSupported = entries.Count(e => e.Availability == CapabilityAvailability.NotSupported);

        var summary = $"{supported} supported, {unavailable} unavailable, {notSupported} not supported";

        return new CapabilityRegistryReport(DateTimeOffset.UtcNow, entries, summary);
    }
}