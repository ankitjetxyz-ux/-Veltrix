# ADR-009: Privacy and Data Collection Model

## Status
Accepted

## Context
The utility monitors system activity to make optimization decisions. This inherently involves collecting data about:
- Running processes
- Resource usage (CPU, GPU, memory)
- Power and thermal state
- User activity patterns

Must define clear boundaries to maintain user trust and comply with privacy expectations.

## Decision
**Strict Local-First, Minimal Collection, No Personal Data**

### Data Classification

| Category | Collected? | Retention | Purpose |
|----------|------------|-----------|---------|
| Process names/paths | Yes | Session + 30 days audit | Activity classification |
| Window titles | Yes (configurable) | Session only* | Activity classification |
| Command lines | Yes (configurable) | Session only* | Workload detection |
| CPU/GPU/Memory usage | Yes | 30 days (aggregated) | Decision engine, telemetry |
| Battery/Power state | Yes | 30 days (aggregated) | Safety constraints |
| Thermal state | Yes | 30 days (aggregated) | Safety constraints |
| User keystrokes | **NO** | — | — |
| Document contents | **NO** | — | — |
| Browser history/URLs | **NO** | — | — |
| Network traffic content | **NO** | — | — |
| Personal identifiers | **NO** | — | — |

*Window titles and command lines stored only in-memory during session; written to audit log only as hashed/redacted references

### Privacy Principles

1. **Purpose Limitation** — Collect only what's needed for optimization
2. **Data Minimization** — No whole-window-title logging; use classification result only
3. **Local Only** — Zero network transmission for core functionality
4. **User Control** — Disable any signal collection; clear history anytime
5. **Transparency** — UI shows exactly what was collected and why
6. **Retention Limits** — Auto-purge after configurable period (default 30 days)

### Implementation Requirements

```csharp
public interface IPrivacyControls
{
    // User-configurable
    bool CollectWindowTitles { get; set; }
    bool CollectCommandLines { get; set; }
    TimeSpan AuditRetention { get; set; }
    TimeSpan TelemetryRetention { get; set; }
    
    // Actions
    Task ClearAllHistoryAsync();
    Task<PrivacyReport> GenerateReportAsync();
}

public class PrivacyReport
{
    public int AuditLogEntries { get; set; }
    public int TelemetrySnapshots { get; set; }
    public DateTime OldestEntry { get; set; }
    public long EstimatedDiskUsageBytes { get; set; }
    public IReadOnlyList<string> DataCategoriesCollected { get; set; }
}
```

### No Telemetry by Default
- No crash reporting to external services
- No usage analytics
- No update checks that transmit hardware IDs
- All optional, opt-in only if added later

## Consequences

### Positive
- Strong privacy posture builds trust
- Simpler compliance (GDPR, CCPA — minimal scope)
- No backend infrastructure needed
- Works fully offline

### Negative
- No automatic crash reports (users must file issues)
- No aggregate usage insights for product decisions
- Local learning limited to single device

### Neutral
- Opt-in telemetry could be added later with full disclosure

## Alternatives Considered
1. **Anonymous telemetry** — Still transmits data, requires infrastructure, trust issues
2. **Full activity logging** — Privacy violation, excessive storage
3. **Cloud-based ML** — Contradicts offline-first principle

## References
- [GDPR Article 5](https://gdpr.eu/article-5-how-to-process-personal-data/)
- Related: ADR-005 (Data Storage), ADR-006 (Activity Detection)