# Veltrix architecture

```mermaid
flowchart LR
    Dashboard["Veltrix.UI · WinUI 3"] <-->|"Session-local IPC"| Agent["Veltrix.Service · User-session agent"]
    Agent --> Windows["Windows capabilities · Power, display, audio, windows"]
    Agent --> Hello["Windows Hello · User consent result"]
    Agent <--> Data[("Local SQLite · Profiles, history, settings")]
    Windows -->|Read-back| Agent
    Agent -->|Measurements and verified results| Dashboard
```

The dashboard displays live and historical state. The background agent discovers device capabilities, monitors the current app, reconciles the active profile, and verifies the result where Windows exposes read-back.

```mermaid
flowchart TD
    Focus["Foreground or window layout changes"] --> Profile["Find the saved profile"]
    Profile --> Policy{"Automation active and control supported?"}
    Policy -->|Yes| Read["Read the current value"]
    Read --> Apply["Apply the requested change"]
    Apply --> Verify["Read back from Windows"]
    Verify --> Display["Show the result and record history"]
    Policy -->|No| Observe["Continue monitoring"]
```

## Installation identity and data

The self-contained installer keeps the original Inno Setup upgrade ID so existing installs update in place. A shared agent mutex prevents the two generations from running in the same Windows session. Veltrix uses separate IPC endpoints and a matching protocol version for its own dashboard and agent.

New installs use `%LOCALAPPDATA%\Veltrix`. An earlier `%LOCALAPPDATA%\AdaptiveComputing` data directory is adopted in place when the Veltrix directory is absent. The SQLite schema and stored identifiers are unchanged. The agent continues to honor an explicitly configured database location. If both directories exist, Veltrix uses its own directory and leaves both intact.

## Design records

See the [architecture decision records](./) for the WinUI, agent, capability, storage, decision, privacy, and testing design.