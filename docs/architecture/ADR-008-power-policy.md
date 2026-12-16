# ADR-008: Power Policy Management Strategy

## Status
Proposed

## Context
Windows provides multiple power management interfaces:
- Power Plans (GUID-based, legacy but widely supported)
- Power Throttling (per-process, Windows 10 1903+)
- EcoQoS (thread-level, Windows 11+)
- Game Mode (system-wide, gaming-focused)
- Modern Standby / Connected Standby

Need a strategy that:
- Uses documented, supported APIs
- Works across Windows 10/11 versions
- Degrades gracefully when features unavailable
- Allows user to define per-activity policies

## Decision
**Power Plan Switching as Primary Mechanism** with **Per-Process Power Throttling** as supplementary control.

### Power Plan Mapping
| User-Facing Policy | Windows Power Plan GUID | Use Case |
|--------------------|------------------------|----------|
| `HighPerformance` | `8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c` | Compilation, gaming, AI training |
| `Balanced` | `381b4222-f694-41f0-9685-ff5bb260df2e` | Coding, general use |
| `PowerSaver` | `a1841308-3541-4fab-bc81-f71556f20b4a` | Reading, idle, battery critical |
| `UltimatePerformance`* | `e9d42b80-6c7e-4b3e-9b4a-8b8c8c8c8c8c` | Workstation, plugged in only |

*Only available on Windows 10 1809+ Pro/Enterprise/Workstation

### Implementation
```csharp
public interface IPowerPolicyManager
{
    Task<Result> SetActivePolicyAsync(PowerPolicy policy);
    Task<PowerPolicy> GetActivePolicyAsync();
    IReadOnlyList<PowerPolicy> GetAvailablePolicies();
    bool IsPolicySupported(PowerPolicy policy);
}

public class WindowsPowerPolicyManager : IPowerPolicyManager
{
    // Uses PowerGetActiveScheme / PowerSetActiveScheme via P/Invoke
    // Validates GUID exists before applying
    // Caches availability per session
}
```

### Per-Process Power Throttling (Supplementary)
```csharp
// For background processes identified as avoidable
// Uses PROCESS_POWER_THROTTLING_STATE (Windows 10 1903+)
public interface IProcessPowerThrottling
{
    Task ThrottleProcessAsync(int pid, bool enable);
    Task<bool> IsThrottlingSupportedAsync();
}
```

### Safety Constraints
- Never switch to `HighPerformance`/`UltimatePerformance` on battery below threshold
- Never switch if thermal state is `Hot` or `Critical`
- Restore previous plan on automation disable or activity change
- Respect OEM power plan customizations (don't delete/create plans)

## Consequences

### Positive
- Power Plans are well-documented, stable APIs
- User-visible in Control Panel / Settings
- Persists across reboots (can be restored)
- Works on all Windows editions

### Negative
- Plan switching is system-wide (affects all processes)
- Requires admin for some plan operations
- Limited granularity vs. per-thread EcoQoS

### Neutral
- EcoQoS/Thread-level for future enhancement

## Alternatives Considered
1. **EcoQoS only** — Too new (Windows 11+), per-thread not system-wide
2. **Power Throttling only** — Per-process, not holistic
3. **Custom processor duty cycling** — Dangerous, undocumented, firmware-dependent

## References
- [Power Management APIs](https://docs.microsoft.com/windows/win32/power/power-management-portal)
- [Power Throttling](https://docs.microsoft.com/windows/win32/procthread/process-power-throttling)
- Related: ADR-004 (Capability Layer), ADR-007 (Decision Engine)