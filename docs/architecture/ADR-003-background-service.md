# ADR-003: Background Service Architecture

## Status
Accepted

## Context
The utility needs a background component that:
- Runs continuously to monitor system state
- Operates without the UI being open
- Can apply power/display policies
- Survives user logon/logoff (if running as service)
- Has appropriate permissions for system changes

## Decision
**.NET Worker Service** running as a **Windows Service** for the background component.

### Architecture
```
┌─────────────────────────────────────────────────────────────┐
│                    Windows Service Host                      │
│  ┌─────────────────────────────────────────────────────┐   │
│  │            Veltrix.Service                 │   │
│  │  ┌──────────────┐  ┌──────────────┐  ┌────────────┐ │   │
│  │  │  Monitoring  │  │   Decision   │  │  Capability │ │   │
│  │  │   HostedSvc  │──▶│   Engine     │──▶│   Layer    │ │   │
│  │  └──────────────┘  └──────────────┘  └────────────┘ │   │
│  │         │                   │                   │     │   │
│  │         ▼                   ▼                   ▼     │   │
│  │  ┌─────────────────────────────────────────────────┐  │   │
│  │  │           State & Audit Store (SQLite)           │  │   │
│  │  └─────────────────────────────────────────────────┘  │   │
│  └─────────────────────────────────────────────────────┘   │
└─────────────────────────────────────────────────────────────┘
```

### Implementation Details
- **Host**: `Microsoft.Extensions.Hosting.WindowsServices`
- **Lifetime**: Runs as `LocalSystem` or dedicated service account
- **Communication**: Named pipes / gRPC for UI ↔ Service IPC
- **Configuration**: JSON + environment variables
- **Logging**: Structured logging to EventLog + file

## Consequences

### Positive
- Runs without user session (survives logoff)
- Elevated privileges for system changes
- Standard Windows service management (sc.exe, Services.msc)
- Integrates with .NET DI, logging, configuration
- Can be installed via MSI/MSIX

### Negative
- Requires administrator to install
- More complex debugging (attach to process)
- UI communication requires IPC mechanism
- Service recovery on crash needs configuration

### Neutral
- Alternative: User-session background task (less privilege, simpler IPC)

## Alternatives Considered
1. **User-session background task** — Simpler IPC, but stops on logoff, limited privileges
2. **Scheduled tasks** — Not continuous, poor for real-time monitoring
3. **WMI/Win32 service in C++** — More complex, no .NET integration

## References
- [.NET Worker Services](https://docs.microsoft.com/aspnet/core/fundamentals/host/hosted-services)
- [Windows Service Lifetime](https://docs.microsoft.com/dotnet/core/extensions/windows-service)
- Related: ADR-004 (Capability Layer), ADR-005 (Data Storage)