# ADR-006: Activity Detection Approach

## Status
Proposed

## Context
The system needs to classify the user's current activity/workload to make appropriate optimization decisions. Simple foreground window title matching is insufficient because:
- Same app (e.g., browser) can be used for reading, video, coding, AI
- Workload characteristics matter more than app name
- Need to detect sustained vs. burst patterns

## Decision
**Multi-signal Activity Classification** combining:
1. **Foreground Application Identity** — Process name, window title, executable path
2. **Process Metadata** — Command line, parent process, loaded modules
3. **Workload Telemetry** — CPU/GPU usage patterns, memory allocation, I/O, network
4. **User-Defined Rules** — Regex on window titles, process names, command lines

### Classification Pipeline
```
Raw Signals → Feature Extraction → Rule Engine → ML Classifier (optional) → Activity Type
```

### Activity Types (Initial)
| Type | Example Triggers | Typical Response |
|------|------------------|------------------|
| `reading` | PDF viewer, browser (static pages), e-reader | Dim display, reduce background |
| `video` | Media players, browser (video elements), streaming apps | Efficient decode, balanced power |
| `social` | Social media apps/sites, short-form video | Smooth scroll, moderate power |
| `coding` | IDEs, editors, terminals (idle) | Responsive, balanced |
| `compilation` | Build tools, sustained high CPU | Performance policy if thermal OK |
| `ai-inference` | Local LLM, ML frameworks, high GPU/NPU | Monitor thermal, throttle if needed |
| `gaming` | Known game processes, GameMode API | High performance, game-specific |
| `idle` | No input, low resource usage | Maximum efficiency |

### Signal Sources (Windows)
- **Foreground**: `GetForegroundWindow`, `GetWindowThreadProcessId`, `GetModuleFileNameEx`
- **Process**: `System.Diagnostics.Process`, WMI `Win32_Process`
- **CPU/GPU**: Performance Counters (`\Processor\% Processor Time`, `\GPU Engine\Utilization`)
- **Memory**: `GlobalMemoryStatusEx`, Working Set
- **Power**: `GetSystemPowerStatus`, Battery APIs
- **Thermal**: `GetThermalInformation` (Windows 10 2004+)

## Consequences

### Positive
- Rich context beyond app name
- Extensible: new signals don't break existing rules
- Explainable: each decision traces to signals
- ML-ready: features extracted for future learning

### Negative
- More complex than simple app matching
- Requires tuning thresholds
- Process inspection needs appropriate permissions

### Neutral
- ML classifier optional (Phase 7), rules-based first

## Alternatives Considered
1. **App-name only** — Too coarse, high false positives
2. **Pure ML** — Black box, hard to debug, needs training data
3. **User manual modes** — Defeats automation purpose

## References
- [Windows Performance Counters](https://docs.microsoft.com/windows/win32/perfctrs/performance-counters-portal)
- [GetThermalInformation](https://docs.microsoft.com/windows/win32/api/thermalapi/nf-thermalapi-getthermalinformation)
- Related: ADR-007 (Decision Engine), ADR-010 (Testing)