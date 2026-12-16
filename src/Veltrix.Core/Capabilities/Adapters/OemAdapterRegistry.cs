namespace Veltrix.Core.Capabilities.Adapters;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;

/// <summary>
/// Registry for managing OEM adapter instances.
/// </summary>
public sealed class OemAdapterRegistry : ICapabilityRegistry
{
    private readonly ILogger<OemAdapterRegistry> _logger;
    private readonly List<IOemAdapter> _adapters = new();
    private readonly Dictionary<string, IOemAdapter> _byId = new(StringComparer.OrdinalIgnoreCase);

    public OemAdapterRegistry(ILogger<OemAdapterRegistry> logger)
    {
        _logger = logger;
    }

    public T? GetCapability<T>() where T : class, ICapability
    {
        var typeName = typeof(T).Name;
        return _adapters.OfType<T>().FirstOrDefault();
    }

    public ICapability? GetCapability(string id)
    {
        return _byId.TryGetValue(id, out var cap) ? cap : null;
    }

    public IReadOnlyList<ICapability> GetAllCapabilities()
    {
        return _adapters;
    }

    public IReadOnlyList<T> GetCapabilities<T>() where T : class, ICapability
    {
        return _adapters.OfType<T>().ToList();
    }

    public void Register(ICapability capability)
    {
        if (capability is not IOemAdapter oemAdapter) throw new ArgumentException("Not an OEM adapter");

        if (_byId.ContainsKey(oemAdapter.Id))
        {
            _logger.LogWarning("OEM adapter {Id} already registered, skipping", oemAdapter.Id);
            return;
        }

        _adapters.Add(oemAdapter);
        _byId[oemAdapter.Id] = oemAdapter;
        _logger.LogInformation("Registered OEM adapter: {Name} ({Vendor})", oemAdapter.Name, oemAdapter.VendorName);
    }

    public bool Unregister(string id)
    {
        if (!_byId.Remove(id, out var adapter))
        {
            _logger.LogWarning("OEM adapter {Id} not found for unregister", id);
            return false;
        }

        _adapters.Remove(adapter);
        return true;
    }

    public async Task RefreshAllAsync(CancellationToken cancellationToken = default)
    {
        var tasks = _adapters.Select(a => a.RefreshAvailabilityAsync(cancellationToken));
        await Task.WhenAll(tasks);

        var supported = _adapters.Count(a => a.Availability == CapabilityAvailability.Supported);
        _logger.LogInformation("OEM adapter refresh complete: {Supported}/{Total} supported", supported, _adapters.Count);
    }

    public CapabilityRegistryReport GenerateReport()
    {
        var adapterReports = _adapters.Select(a =>
        {
            var r = a.GetReport();
            return new CapabilityReportEntry(r.CapabilityId, r.Name, r.Availability, r.Details, r.Metadata);
        }).ToList();
        var supported = adapterReports.Count(r => r.Availability == CapabilityAvailability.Supported);

        return new CapabilityRegistryReport(
            DateTimeOffset.UtcNow,
            adapterReports,
            $"{supported} OEM adapters supported out of {adapterReports.Count}");
    }
}