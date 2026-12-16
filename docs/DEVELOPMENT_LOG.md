# Development Log

## 2024-01-15 — Phase 1: Repository Foundation & Architecture (Milestone 0)

### Completed
- **Repository structure** created with docs, src, tests directories
- **Documentation**: README.md, CONTRIBUTING.md, CODE_OF_CONDUCT.md, LICENSE (MIT)
- **Architecture Decision Records (10 ADRs)** in docs/architecture/:
  - ADR-001: C#/.NET 8 as primary language/runtime
  - ADR-002: WinUI 3 for desktop UI
  - ADR-003: .NET Worker Service as Windows Service for background
  - ADR-004: Capability Layer pattern for hardware abstraction
  - ADR-005: SQLite + JSON for local data storage
  - ADR-006: Multi-signal activity detection approach
  - ADR-007: Rule-based decision engine with pluggable strategies
  - ADR-008: Power plan switching via Windows APIs
  - ADR-009: Strict local-first privacy model
  - ADR-010: Multi-layer testing with GitHub Actions CI

- **CI/CD**: GitHub Actions workflow (build, test, static analysis, dependency scan, docs check)
- **Issue templates**: Bug report, Feature request, Hardware compatibility

### Core Domain Models (Veltrix.Core)
- Enums: ActivityType, PowerPolicy, DisplayProfile, BackgroundPolicy, ThermalState, PowerSource, CapabilityAvailability, CapabilityResult, SafetyCheckCategory, ActionImpact
- Models: ActivityContext, SystemState, UserPreferences, OptimizationAction hierarchy, DecisionResult, DecisionReason, SafetyCheck, AuditEntry, TelemetrySnapshot, RestorePoint

### Interfaces (Veltrix.Core.Interfaces)
- ICapability, IPowerPolicyCapability, IDisplayCapability, IBackgroundCapability, ITelemetryCapability, ICapabilityRegistry
- IDecisionEngine, IActivityStrategy, IPolicyValidator

### Decision Engine (Veltrix.Core.DecisionEngine)
- DecisionEngine with safety constraint evaluation (battery, thermal, power source, blocked processes, rate limiting)
- PolicyValidator with capability checks and action-specific validation
- 8 Activity Strategies: Reading, Video, Social, Coding, Compilation, AI Inference, Gaming, Idle

### Capability Layer (Veltrix.Core.Capabilities)
- CapabilityRegistry for managing all capabilities
- Windows implementations:
  - WindowsTelemetryCapability: CPU/GPU/Memory/Battery/Thermal/Foreground via Performance Counters + WMI
  - WindowsPowerPolicyCapability: Power plan switching via powrprof.dll
  - WindowsDisplayCapability: Brightness/profiles via dxva2.dll + DDC/CI via VCP codes, WMI fallback
  - WindowsBackgroundCapability: Process power throttling (Windows 10 1903+)

### Unit Tests (Veltrix.Tests)
- 6 test classes covering decision engine, policy validator, models, capability registry, activity detector, state store

### Integration Tests (Veltrix.IntegrationTests)
- Capability integration, decision engine integration, monitoring integration

## 2024-01-15 — Phase 2: Background Service (Milestones 1-3) ✅

### Background Service (Veltrix.Service)
- **Program.cs**: Host builder with DI, Windows Service registration, capability registration
- **CapabilityInitializationService**: Periodic capability refresh (5 min interval)
- **ActivityDetector**: Rule-based classification using process name, window title, executable path
- **MonitoringService**: 30s loop - detect → evaluate → audit → apply → telemetry
- **State Management**: SqliteStateStore implementing IStateStore + IAuditLogger
  - Tables: preferences, audit_log, telemetry, restore_points with indexes
  - Full CRUD for preferences, telemetry, restore points, audit entries
- **IPC Server**: Named pipe server for UI communication
  - Commands: get_status, get/set_preferences, apply_action, restore, get_audit, get_telemetry, get_capabilities, set_automation
- **Configuration**: appsettings.json with monitoring interval, IPC options, state store path

### UI Application (Veltrix.UI)
- WinUI 3 app with MVVM (CommunityToolkit.Mvvm)
- **Styles**: Colors.xaml (light theme), CommonStyles.xaml (cards, metrics, badges, buttons)
- **Services**:
  - IpcClient: Named pipe client with auto-reconnect
  - IpcConnectionService: Background service maintaining connection
  - PreferencesService: Local cache with IPC sync, INotifyPropertyChanged
  - NotificationService: InfoBar/ContentDialog wrapper
- **ViewModels**:
  - MainViewModel: Dashboard status, metrics, automation toggle, quick actions
  - SettingsViewModel: General, privacy, advanced, activity-specific settings
  - ActivityViewModel: Filterable audit history
  - TelemetryViewModel: LiveCharts 2x2 grid for CPU, memory, battery, thermal
- **Views**:
  - MainWindow: NavigationView with Dashboard, Activity, Telemetry, Settings
  - DashboardPage: Master toggle, status badge, metrics grid, last action, quick actions, recent activity list
  - SettingsPage: Collapsible sections for general/privacy/advanced/activity settings
  - ActivityPage: Date/activity filters, detailed audit list
  - TelemetryPage: 2x2 chart grid with LiveCharts
- **Converters**: ActivityToColor, ActivityToString, Percent, ThermalToColor, BoolToBrush, BoolToString, TimeAgo, DateTime
- **Packaging**: Package.appxmanifest with runFullTrust capability

## 2024-01-15 — Phase 3: Display Preferences & Hardware Adapters (Milestones 4-6) ✅

### Display Capability Enhancement (Veltrix.Core.Capabilities)
- **WindowsDisplayCapability**: Enhanced DDC/CI implementation via VCP codes
  - Color temperature control (Cool/Neutral/Warm profiles)
  - Brightness control (0-100%)
  - Multi-monitor support (dxva2.dll + WMI fallback)
  - VCP feature code queries (0x10=brightness, 0x16=red gain, 0x18=green gain, 0x1A=blue gain)
  - Multi-profile storage with color distance matching

### OEM Hardware Adapters
- **IOemAdapter** interface: Base abstraction for vendor-specific controls
- **ThermalCapability**: Fan profile management
- **IGpuPerformanceCapability**: GPU power/clock control
- **IPowerExtensionsCapability**: Charge thresholds, conservation modes

#### DellAdapter (src/Veltrix.Core/Capabilities/Adapters/DellAdapter.cs)
- Dell WMI thermal management (WmiHeatSubsystem, WmiFan)
- Dell GPU performance via WMI (MSAcpi_AssociatedPowerResource)
- Dell battery charge thresholds and conservation modes
- Model detection via Win32_ComputerSystemProduct

#### LenovoAdapter (src/Veltrix.Core/Capabilities/Adapters/LenovoAdapter.cs)
- Lenovo thermal management (LenovoIdeapadTcoInfo, LenovoFan, LenovoTcoTemperature)
- Lenovo GPU detection and metrics via WMI
- Lenovo battery conservation modes

#### AsusAdapter (src/Veltrix.Core/Capabilities/Adapters/AsusAdapter.cs)
- ASUS thermal management (ASUSITM, ASUSFan, ASUSTcoTemperature)
- ASUS GPU detection via WMI
- ASUS power/battery management

#### HPAdapter (src/Veltrix.Core/Capabilities/Adapters/HpAdapter.cs)
- HP thermal management (HPTcoTemperature, HPFan)
- HP GPU detection via WMI
- HP battery management with charge thresholds

### OEM Adapter Registry (Veltrix.Core.Capabilities.Adapters.OemAdapterRegistry)
- Manages OEM adapter instances
- Auto-detects applicable adapter based on hardware identification
- Generates comprehensive capability reports
- Refreshes availability for all adapters

### OEM Integration in MonitoringService
- **ApplyOemPolicyAsync**: Dispatches to applicable OEM adapter
- **ApplyOemPowerAsync/DisplayAsync/BackgroundAsync**: Routes to appropriate OEM thermal/display/background controls
- **Fallback chain**: Standard Windows APIs → OEM adapters if standard not supported
- **OemRegistry**: Registered in DI container, refreshed periodically

### OEM Capability Interfaces
- **IThermalCapability**: Fan profile (Silent/Balanced/Performance/Auto), sensors, thermal throttling info
- **IGpuPerformanceCapability**: GPU profile, metrics, power/clock control
- **IPowerExtensionsCapability**: Charge thresholds (start/stop%), conservation modes (Disabled/Enabled/Adaptive)

### Key Data Types
- **FanProfile**: Silent=1, Balanced=2, Performance=3, Custom=4, Auto=5
- **FanSensor**: Name, CurrentRpm, MinRpm, MaxRpm, IsGpuFan
- **GpuMetrics**: CoreClock, MemoryClock, Temperature, PowerDraw, Utilization, FanSpeed
- **BatteryChargeThresholds**: StartThresholdPercent, StopThresholdPercent
- **BatteryConservationMode**: Disabled=0, Enabled=1, Adaptive=2

### Next Steps (Phase 4: Milestones 7-8)
- [ ] Milestone 7: Personalization - local ML for activity classification improvement (Phase 8+)
- [ ] Milestone 8: Public beta - installer (MSIX), compatibility matrix, reproducible benchmarks, security review

### Technical Debt / Known Issues
1. WindowsDisplayCapability.DdcCi: DDC/CI implementation needs real hardware testing
2. OEM Adapters: WMI queries depend on specific driver/firmware versions; results vary by laptop model
3. SqliteStateStore: Synchronous operations during monitoring loop - may need async refactoring
4. IPC Protocol: Current JSON-based - could use protobuf/MessagePack for performance
5. Installer: MSIX packaging requires code signing; self-contained win-x64 publish works