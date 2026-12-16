# ADR-007: Decision Engine Design

## Status
Proposed

## Context
The decision engine is the core logic that:
1. Receives classified activity + system context
2. Consults user preferences and safety constraints
3. Proposes an optimization action
4. Validates it through the policy validator
5. Executes via capability layer
6. Records audit trail

Must be deterministic, explainable, and testable.

## Decision
**Rule-Based Decision Engine with Pluggable Strategies**

### Core Flow
```csharp
public interface IDecisionEngine
{
    Task<DecisionResult> EvaluateAsync(ActivityContext context, SystemState state);
}

public record DecisionResult(
    bool ShouldAct,
    OptimizationAction? Action,
    DecisionReason Reason,
    IReadOnlyList<SafetyCheck> SafetyChecks
);

public record DecisionReason(
    string PrimaryFactor,
    IReadOnlyDictionary<string, object> ContributingFactors,
    string HumanReadableExplanation
);
```

### Strategy Pattern for Activity Types
```csharp
public interface IActivityStrategy
{
    ActivityType Type { get; }
    Task<OptimizationAction?> ProposeActionAsync(ActivityContext ctx, SystemState state, UserPreferences prefs);
    bool IsApplicable(ActivityContext ctx, SystemState state);
}

// Example: CompilationStrategy
public class CompilationStrategy : IActivityStrategy
{
    public ActivityType Type => ActivityType.Compilation;
    
    public bool IsApplicable(ActivityContext ctx, SystemState state) 
        => ctx.Type == ActivityType.Compilation 
        && state.CpuUsage > 70 
        && state.Duration > TimeSpan.FromMinutes(2);
    
    public async Task<OptimizationAction?> ProposeActionAsync(...) 
    {
        if (state.BatteryPercent < prefs.MinBatteryForPerformance) return null;
        if (state.ThermalState >= ThermalState.Hot) return null;
        
        return new SetPowerPolicyAction(PowerPolicy.HighPerformance);
    }
}
```

### Safety Constraints (Always Evaluated)
| Constraint | Check | Action if Failed |
|------------|-------|------------------|
| Battery | `BatteryPercent >= MinBatteryThreshold` | Defer/skip performance policies |
| Thermal | `ThermalState <= MaxAllowedThermalState` | Defer/skip performance policies |
| Power Source | `IsPluggedIn || BatteryPercent > Critical` | Limit to balanced/efficient policies |
| User Override | `AutomationEnabled && !ManualOverrideActive` | Skip all automated changes |
| Blocked Processes | `!BlockedProcesses.Contains(foreground)` | Skip |
| Capability | `Capability.Availability == Supported` | Skip unsupported actions |

### Decision Priority
1. **Safety vetoes** (hard stops)
2. **User manual override** (explicit user choice)
3. **Activity-specific strategy** (proposes action)
4. **Fallback: efficiency strategy** (idle/light use → efficient)
5. **No action** (if nothing applicable or safe)

## Consequences

### Positive
- Deterministic: same inputs → same decision
- Testable: each strategy unit-testable in isolation
- Explainable: `DecisionReason` traces full logic
- Extensible: new activities = new strategies
- Auditable: full decision trail in SQLite

### Negative
- Rule maintenance as activities grow
- Threshold tuning needed per hardware class

### Neutral
- ML can replace/enhance strategies later (Phase 7)

## Alternatives Considered
1. **Single giant decision function** — Untestable, unmaintainable
2. **Pure ML** — Unexplainable, hard to validate safety
3. **Decision tables** — Good but less flexible for complex logic

## References
- Related: ADR-006 (Activity Detection), ADR-008 (Power Policy), ADR-010 (Testing)