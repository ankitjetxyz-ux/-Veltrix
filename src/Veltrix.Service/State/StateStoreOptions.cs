namespace Veltrix.Service.State;

/// <summary>
/// Configuration options for state store.
/// </summary>
public sealed class StateStoreOptions
{
    /// <summary>Custom database directory. If null, uses the Veltrix data directory</summary>
    public string? DatabasePath { get; set; }
}