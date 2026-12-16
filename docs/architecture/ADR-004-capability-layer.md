# ADR-004: Capability Layer and Hardware Abstraction

## Status
Accepted

## Context
Windows laptops vary significantly in hardware capabilities:
- Different OEMs expose different controls (fan curves, turbo modes, thermal profiles)
- Not all hardware supports all Windows power/display APIs
- Driver versions affect available features
- Must degrade gracefully when capabilities are missing

## Decision
**Capability Layer Pattern** — Abstract all hardware interactions behind interfaces with runtime capability detection.

### Architecture
```csharp
// Core interface
public interface IPowerPolicyCapability
{
    CapabilityAvailability Availability { get; }
    Task<Result> SetPowerPolicyAsync(PowerPolicy policy);
    Task<PowerPolicy> GetCurrentPolicyAsync();
}

// Windows implementation
public class WindowsPowerPolicyCapability : IPowerPolicyCapability
{
    public CapabilityAvailability Availability => DetectAvailability();
    
    public async Task<Result> SetPowerPolicyAsync(PowerPolicy policy) 
    { /* Call PowerSetActiveScheme */ }
    
    private CapabilityAvailability DetectAvailability() 
    { /* Check OS version, driver support */ }
}

// Optional OEM adapter
public class DellThermalCapability : IThermalCapability
{
    public CapabilityAvailability Availability => DetectDellSupport();
    // Dell-specific WMI/SMBIO calls
}
```

### Capability Registry
```csharp
public interface ICapabilityRegistry
{
    T GetCapability<T>() where T : ICapability;
    IEnumerable<ICapability> GetAllCapabilities();
    CapabilityReport GenerateReport();
}
```

## Consequences

### Positive
- Clean separation: core logic never calls Windows APIs directly
- Easy to test with mock capabilities
- Graceful degradation built-in
- OEM adapters can be added without touching core
- Clear capability reporting for UI

### Negative
- Additional abstraction layer
- More interfaces to maintain
- Capability detection logic can be complex

### Neutral
- Requires disciplined interface design

## Alternatives Considered
1. **Direct API calls in core** — Tight coupling, hard to test, no graceful degradation
2. **Plugin system (MEF/AssemblyLoadContext)** — Over-engineered for this scope
3. **Strategy pattern only** — Doesn't address detection/availability

## References
- Related: ADR-003 (Background Service), ADR-008 (Power Policy)