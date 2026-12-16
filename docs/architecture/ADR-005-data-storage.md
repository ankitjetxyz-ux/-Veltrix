# ADR-005: Local Data Storage (SQLite + JSON)

## Status
Accepted

## Context
The application needs to store:
- User preferences and per-activity settings
- Audit log of decisions and applied changes
- Historical system telemetry (for local learning)
- Capability detection results (cached)
- Restore points for settings changed by the utility

Requirements:
- Local-first, no cloud dependency
- Structured queries for audit/analytics
- Human-readable config for user editing
- Lightweight, zero-config deployment
- ACID for audit integrity

## Decision
**SQLite for structured data + JSON for configuration**

### Storage Allocation

| Data Type | Storage | Rationale |
|-----------|---------|-----------|
| User preferences | JSON (`appsettings.json`) | Human-editable, version-controllable |
| Per-activity rules | JSON (`activities.json`) | Structured but editable |
| Audit log | SQLite | High volume, querying, integrity |
| Telemetry history | SQLite | Time-series queries, retention policies |
| Capability cache | JSON | Simple key-value, infrequent writes |
| Restore points | SQLite | Transactional, relational to audit |

### Schema Overview (SQLite)

```sql
-- Audit log of all decisions
CREATE TABLE audit_log (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    timestamp_utc TEXT NOT NULL,
    activity_type TEXT NOT NULL,
    trigger_reason TEXT NOT NULL,
    proposed_action TEXT NOT NULL,  -- JSON
    validation_result TEXT NOT NULL, -- JSON
    applied BOOLEAN NOT NULL,
    restore_data TEXT,  -- JSON for rollback
    duration_ms INTEGER
);

-- Telemetry snapshots
CREATE TABLE telemetry_snapshots (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    timestamp_utc TEXT NOT NULL,
    cpu_usage REAL,
    gpu_usage REAL,
    memory_pressure REAL,
    battery_percent INTEGER,
    power_source TEXT,
    thermal_state TEXT,
    foreground_app TEXT
);

-- Restore points for settings changes
CREATE TABLE restore_points (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    audit_log_id INTEGER NOT NULL,
    setting_category TEXT NOT NULL,  -- 'power', 'display', 'background'
    previous_value TEXT NOT NULL,    -- JSON
    FOREIGN KEY (audit_log_id) REFERENCES audit_log(id)
);

-- Indexes for common queries
CREATE INDEX idx_audit_timestamp ON audit_log(timestamp_utc);
CREATE INDEX idx_telemetry_timestamp ON telemetry_snapshots(timestamp_utc);
```

### JSON Configuration Structure

```json
{
  "automation": {
    "enabled": true,
    "requireConfirmation": false
  },
  "activities": {
    "reading": {
      "displayProfile": "warm",
      "powerPolicy": "balanced",
      "backgroundPolicy": "reduce"
    },
    "coding": {
      "displayProfile": "cool",
      "powerPolicy": "performance",
      "backgroundPolicy": "normal"
    }
  },
  "safety": {
    "minBatteryPercent": 20,
    "maxThermalState": "warm",
    "blockedProcesses": ["security", "windows-update"]
  }
}
```

## Consequences

### Positive
- SQLite: ACID, SQL queries, single file, no server
- JSON: Human-readable, git-friendly, simple parsing
- Both: Zero external dependencies, easy backup

### Negative
- SQLite: Not ideal for high-frequency writes (mitigate with batching)
- JSON: No schema enforcement (mitigate with validation on load)
- Two formats: Slight complexity in data access layer

### Neutral
- Consider LiteDB as alternative (single format) but less standard

## Alternatives Considered
1. **SQL Server LocalDB** — Heavy, requires installation
2. **LiteDB** — Single format but less mature, no SQL
3. **XML** — Verbose, legacy
4. **Registry** — Not portable, size limits, hard to query
5. **Pure JSON files** — No ACID, poor for audit log queries

## References
- [SQLite Documentation](https://sqlite.org/docs.html)
- [Microsoft.Data.Sqlite](https://docs.microsoft.com/dotnet/standard/data/sqlite)
- Related: ADR-003 (Background Service), ADR-009 (Privacy)