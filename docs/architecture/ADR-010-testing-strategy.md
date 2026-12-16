# ADR-010: Testing Strategy and CI

## Status
Proposed

## Context
The project involves system-level code that:
- Calls Windows APIs via P/Invoke
- Modifies system power/display settings
- Runs as a Windows Service
- Must be safe and restorable

Requires a comprehensive testing strategy covering unit, integration, and hardware compatibility testing.

## Decision
**Multi-Layer Testing Strategy** with GitHub Actions CI

### Test Layers

| Layer | Scope | Tools | Target Coverage |
|-------|-------|-------|-----------------|
| Unit | Pure logic (decision engine, rules, models) | xUnit, Moq, FluentAssertions | ≥90% core logic |
| Integration | Capability layer, Windows API wrappers | xUnit, Testcontainers (Windows) | Key paths |
| Contract | Capability interface compliance | xUnit, custom test harness | All implementations |
| Hardware Compatibility | Real device testing | Manual + automated scripts | Per-milestone matrix |
| Safety/Restoration | Verify rollback, no system damage | Custom test suite | 100% critical paths |

### CI Pipeline (GitHub Actions)

```yaml
# .github/workflows/ci.yml
name: CI

on: [push, pull_request]

jobs:
  build-and-test:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - name: Setup .NET
        uses: actions/setup-dotnet@v4
        with:
          dotnet-version: '8.0.x'
      - name: Restore
        run: dotnet restore
      - name: Build
        run: dotnet build --no-restore --configuration Release
      - name: Unit Tests
        run: dotnet test --no-build --configuration Release --filter "Category=Unit" --collect:"XPlat Code Coverage"
      - name: Integration Tests
        run: dotnet test --no-build --configuration Release --filter "Category=Integration"
      - name: Upload Coverage
        uses: codecov/codecov-action@v3

  static-analysis:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - name: Setup .NET
        uses: actions/setup-dotnet@v4
      - name: Run Analyzers
        run: dotnet build --configuration Release /p:RunAnalyzers=true
      - name: StyleCop
        run: dotnet tool run stylecop --project .
```

### Unit Test Patterns

```csharp
// Decision engine tests
public class CompilationStrategyTests
{
    [Fact]
    public async Task ProposeAction_CpuHigh_BatteryOk_ReturnsHighPerformance()
    {
        // Arrange
        var strategy = new CompilationStrategy();
        var ctx = ActivityContext.ForCompilation(duration: TimeSpan.FromMinutes(5));
        var state = SystemState.Create(cpu: 85, battery: 80, thermal: ThermalState.Cool);
        var prefs = UserPreferences.Default with { MinBatteryForPerformance = 20 };
        
        // Act
        var action = await strategy.ProposeActionAsync(ctx, state, prefs);
        
        // Assert
        action.Should().BeOfType<SetPowerPolicyAction>()
            .Which.Policy.Should().Be(PowerPolicy.HighPerformance);
    }
    
    [Fact]
    public async Task ProposeAction_ThermalHot_ReturnsNull()
    {
        // Arrange
        var state = SystemState.Create(cpu: 85, battery: 80, thermal: ThermalState.Hot);
        
        // Act
        var action = await strategy.ProposeActionAsync(ctx, state, prefs);
        
        // Assert
        action.Should().BeNull();
    }
}

// Capability layer tests (with mocks)
public class WindowsPowerPolicyCapabilityTests
{
    [Fact]
    public async Task SetPowerPolicy_UnsupportedPlan_ReturnsError()
    {
        // Mock P/Invoke to return "not found"
        // Verify graceful error handling
    }
}
```

### Hardware Compatibility Matrix

| Milestone | Test Devices | Windows Versions | Scenarios |
|-----------|--------------|------------------|-----------|
| M1 | 2+ | 10 21H2, 11 22H2 | Monitor only |
| M3 | 3+ | 10 21H2, 11 22H2, 11 23H2 | Power plan switching |
| M4 | 3+ | 11 22H2+ | Display brightness |
| M6 | 5+ (multi-OEM) | Latest 2 | OEM adapters |
| M8 | 10+ (community) | Supported range | Full matrix |

### Safety Testing Requirements

Every system-changing feature must have:
1. **Pre-change snapshot** test
2. **Apply change** test
3. **Verify change applied** test
4. **Trigger restore** test
5. **Verify restore complete** test
6. **Crash during change** simulation (service kill)
7. **Verify auto-restore on restart** test

## Consequences

### Positive
- High confidence in safety-critical code
- CI catches regressions early
- Hardware matrix documents real compatibility
- Restoration testing prevents "bricked" settings

### Negative
- Windows runners in CI have cost/limits
- Hardware testing requires physical devices
- Integration tests slower than unit tests

### Neutral
- Consider self-hosted runners for hardware tests

## Alternatives Considered
1. **Unit tests only** — Misses Windows API integration issues
2. **Manual testing only** — Not repeatable, doesn't scale
3. **No CI** — Guarantees regressions

## References
- [GitHub Actions Windows Runners](https://docs.github.com/actions/using-github-hosted-runners/about-github-hosted-runners)
- [xUnit Documentation](https://xunit.net/)
- Related: ADR-003 (Background Service), ADR-007 (Decision Engine)