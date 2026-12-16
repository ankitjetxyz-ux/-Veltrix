# Testing & Build Guide

## Building the Solution

### Prerequisites
- Windows 10 1809+ / Windows 11
- .NET 8.0 SDK
- Visual Studio 2022 (Community/Professional/Enterprise) or VS Code
- Windows App SDK (for UI project)

### Build Commands

#### Option 1: Visual Studio
1. Open `Veltrix.sln` in Visual Studio 2022
2. Set startup project to `Veltrix.UI`
3. Press F5 or Build → Start Debugging

#### Option 2: Command Line
```bash
# From the solution root
dotnet build Veltrix.sln --configuration Release

# Or build specific projects
dotnet build src/Veltrix.Core/Veltrix.Core.csproj --configuration Release
dotnet build src/Veltrix.Service/Veltrix.Service.csproj --configuration Release
dotnet build src/Veltrix.UI/Veltrix.UI.csproj --configuration Release -r win-x64 --self-contained false
```

#### Option 3: Publish Self-Contained
```bash
dotnet publish src/Veltrix.UI/Veltrix.UI.csproj \
  --configuration Release \
  -r win-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -o ./publish
```

## Running the Application

### Running the Service (Background)
```bash
# From the service project directory
cd src/Veltrix.Service
dotnet run --configuration Release
```

The service will start as a Windows Service. To install:
```bash
# Install as Windows Service
sc.exe create "VeltrixService" binPath="dotnet src/Veltrix.Service/bin/Release/Veltrix.Service.dll" start= auto

# Or use the Host builder which auto-registers
```

### Running the UI
```bash
# From the UI project directory
cd src/Veltrix.UI
dotnet run --configuration Release
```

### First-Time Launch
1. The application will initialize all capabilities
2. IPC connection will be established between UI and Service
3. User preferences will load from `%LOCALAPPDATA%\Veltrix\state.db`
4. First run will show default settings

## Complete UI Flow

### 1. Main Window Launch
- NavigationView with 4 sections: Dashboard, Activity, Telemetry, Settings
- Connection indicator (green dot + "Connected" if IPC active, gray otherwise)
- Auto-initializes on load

### 2. Dashboard Page (Default Landing)
**Master Toggle**
- Toggle switch at top-left controls automation enable/disable
- When OFF: All automated optimization is disabled
- When ON: System responds to activity detection

**Current Activity Display**
- Large badge showing current activity type with color coding:
  - Reading (red), Video (blue), Social (purple), Coding (green), 
  - Compilation (yellow), AI Inference (magenta), Gaming (orange), Idle (gray)
- Foreground application name below the badge
- Confidence percentage (0-100%)

**System Health Metrics Grid** (2x2)
- **Top-Left**: CPU Usage % (blue text)
- **Top-Right**: Memory Pressure % (green text)
- **Bottom-Left**: Battery % with power source indicator (orange text)
- **Bottom-Right**: Thermal state with color:
  - Green = Cool, Orange = Warm, Red = Hot, DarkRed = Critical

**Last Optimization**
- Shows last action taken (e.g., "SetPowerPolicy: HighPerformance")
- Reason for the decision
- Timestamp (relative: "just now", "2m ago", "1h ago")

**Quick Actions** (bottom row)
- **Restore Power Policy**: Restores previous power plan
- **Restore Display**: Restores previous display settings
- **Open Settings**: Navigates to Settings page

**Recent Decisions** (scrollable list)
- Each entry shows:
  - Activity icon + type label
  - Foreground process name
  - Time ago (TimeAgoConverter)
  - Proposed action type
  - Decision explanation (brief)
  - Applied/Status badge (Green = Applied, Orange = Skipped)

### 2. Settings Page
**General Section**
- Automation Enabled toggle (master switch)
- Min Battery for Performance (5-100%, default 20%)
- Max Thermal for Performance (Cool/Warm/Hot/Critical dropdown)

**Privacy Section**
- Collect Window Titles: ON/OFF (default ON, stored in memory only)
- Collect Command Lines: ON/OFF (default OFF, more sensitive)
- Audit Retention (1-365 days, default 30)
- Telemetry Retention (1-365 days, default 30)

**Advanced Section**
- Min Policy Change Interval (1-60 min, default 2 min)
- Telemetry Interval (5-300 sec, default 30 sec)
- Debug Logging: ON/OFF (default OFF)

**Activity-Specific Optimizations** (scrollable list)
Per-activity configuration cards:
- Reading: Warm display profile, Balanced power, Reduce background
- Video: Neutral profile, Balanced power, Normal background
- Social: Neutral profile, Balanced power, Normal background
- Coding: Cool display profile, Balanced power, Normal background
- Compilation: Cool display profile, HighPerformance power, Reduce background
- AI Inference: Cool display profile, HighPerformance power, Reduce background
- Gaming: Neutral profile, HighPerformance power, Minimal background
- Idle: Warm display profile, PowerSaver power, Minimal background

Each card has:
- Activity type color bar
- Enabled toggle
- Display profile dropdown (Cool/Neutral/Warm/Custom)
- Power policy dropdown (PowerSaver/Balanced/HighPerformance/UltimatePerformance)
- Background policy dropdown (Normal/Reduce/Minimal)

**Action Buttons** (bottom)
- **Reset to Defaults**: Restores all settings to original values
- **Save Settings**: Saves all changes via IPC to background service

### 3. Activity History Page
**Filters**
- Date picker: "Since" date for filtering
- Activity type dropdown: All/Reading/Video/Social/Coding/Compilation/AI Inference/Gaming/Idle

**Data Grid**
- Each row (AuditEntry) shows:
  - Activity icon + type
  - Foreground process name
  - Timestamp (TimeAgoConverter: "just now", "5m ago", "2h ago", etc.)
  - Proposed action type (e.g., "SetPowerPolicy")
  - Reason explanation (brief text)
  - Applied status badge (Green check = Applied, Orange clock = Skipped)

**Actions**
- **Refresh**: Reloads audit entries from service

### 4. Telemetry Page
**2x2 Chart Grid** (LiveCharts2)
- **Top-Left**: CPU Usage over time (blue line series, 0-100% Y-axis)
- **Top-Right**: Memory Pressure over time (green line series, 0-100% Y-axis)
- **Bottom-Left**: Battery Level over time (orange line series, 0-100% Y-axis)
- **Bottom-Right**: Thermal State over time (step line: Green/Coral/Red/DarkRed)

**Time Range**
- DatePicker to set "Since" timestamp
- Default: Last hour

**Actions**
- **Refresh**: Reloads last 500 telemetry snapshots from service

## Core Logic Flow (What's Working)

### Activity Detection Pipeline
```
Foreground Window → ActivityDetector → Classify → ActivityContext → DecisionEngine → PolicyValidator → Capability Layer → Windows APIs
```

**What's implemented and testable:**
1. **Activity Detection**: Rule-based classification using process name, window title, executable path patterns
   - 8 activity types with confidence thresholds
   - Idle detection after 5 minutes of no input
   - Process blacklist blocking (Windows system processes)

2. **Safety Constraints** (fully testable without hardware):
   - Battery level check (blocks performance on low battery)
   - Thermal state check (blocks performance when Hot/Critical)
   - Power source check (blocks UltimatePerformance on battery)
   - Blocked process check (system processes cannot be optimized)
   - Rate limiting (minimum interval between policy changes)

3. **Decision Engine** (unit-testable):
   - Evaluates activity + system state + preferences
   - Returns ShouldAct flag + OptimizationAction or NoAction
   - Full audit trail in SQLite
   - All safety checks traceable

4. **Policy Validator** (unit-testable):
   - Validates proposed actions against capabilities
   - Returns ValidationResult (IsValid + SafetyChecks + RejectionReason)
   - Handles capability unavailable gracefully

5. **SqliteStateStore** (testable via integration tests):
   - Save/load user preferences
   - Audit log entries with full persistence
   - Restore points with JSON serialization
   - Telemetry snapshots with history querying

**What requires hardware/OEM adapters:**
- Display brightness control (DDC/CI - needs physical monitor)
- OEM thermal/fan control (Dell/Lenovo/ASUS/HP specific)
- Power plan switching (works on most Windows systems)
- Foreground window detection (works on all Windows)

## How to Verify the Coded Logic Works

### 1. Unit Tests (Run Immediately)
```bash
# From solution root
dotnet test Veltrix.Tests\Veltrix.Tests.csproj --configuration Release
dotnet test Veltrix.IntegrationTests\Veltrix.IntegrationTests.csproj --configuration Release
```

**Expected test results:**
- All DecisionEngine tests pass (automation disabled, blocked processes, battery/thermal constraints)
- All PolicyValidator tests pass (battery/thermal/power source checks)
- All Model tests pass (ActivityContext factories, SystemState helpers, UserPreferences)
- All CapabilityRegistry tests pass (register/get, refresh, report generation)
- All ActivityDetector tests pass (activity classification, duration tracking)
- All SqliteStateStore tests pass (preferences round-trip, telemetry, restore points, audit)

### 2. Integration Tests (Run After Build)
```bash
dotnet test --filter "FullyQualifiedName~CapabilityIntegrationTests" --configuration Release
dotnet test --filter "FullyQualifiedName~DecisionEngineIntegrationTests" --configuration Release
dotnet test --filter "FullyQualifiedName~MonitoringIntegrationTests" --configuration Release
```

### 3. Manual Verification Flow

#### Step A: Build and Launch
```bash
dotnet run --project src/Veltrix.UI\Veltrix.UI.csproj
```

#### Step B: Verify Service Connection
1. Launch the application
2. Check the connection indicator in the NavigationView footer
3. Should show "Connected" with green dot if IPC is working
4. If "Disconnected", check that the service project is also running

#### Step B: Test Activity Detection
1. Open a PDF reader (Adobe Acrobat, Foxit, Sumatra PDF)
   - Should display "Reading" badge in red
2. Open a video player (VLC, Movies & TV)
   - Should display "Video" badge in blue
3. Open your IDE (VS Code, Rider, Visual Studio)
   - Should display "Coding" badge in green
4. Start a build/compilation (msbuild, dotnet build)
   - Wait for sustained CPU usage
   - Should display "Compilation" badge in yellow after ~30s
5. Play a game (if available)
   - Should display "Gaming" badge in orange
6. Sit idle (no keyboard/mouse input for 5+ minutes)
   - Should display "Idle" badge in gray

#### Step C: Test Safety Constraints
1. **Low Battery Test**:
   - Unplug charger (simulate battery mode)
   - Start a compilation task
   - Should NOT apply HighPerformance power policy
   - Audit log should show "BatteryLevel" safety check failed

2. **High Thermal Test**:
   - (Requires thermal sensor) or simulate
   - The system should block performance policies when thermal is Hot/Critical

3. **Power Source Test**:
   - On battery vs. AC power
   - HighPerformance policy should only apply on AC power

#### Step D: Test Policy Application
1. **Power Plan Switching**:
   - Ensure on AC power with good battery
   - Set automation to ON
   - Perform a coding task
   - Should switch to Balanced power policy
   - Verify in Windows Power Settings
   - Should restore previous policy when activity changes

2. **Display Profile**:
   - If DDC/CI supported monitor connected:
     - Should be able to switch between Cool/Neutral/Warm
     - Verify via monitor OSD (On-Screen Display)
   - If not supported: Should gracefully show "Not Supported"

#### Step D: Test Preferences Persistence
1. **Save/Load Settings**:
   - Go to Settings page
   - Change "Min Battery for Performance" to 30%
   - Click "Save Settings"
   - Close and reopen application
   - Should retain the 30% setting
   - Verify in `%LOCALAPPDATA%\Veltrix\state.db`

2. **Reset to Defaults**:
   - Click "Reset to Defaults" in Settings
   - Should revert all changes
   - Verify audit log has reset entry

### 3. OEM Adapter Verification (If Supported Hardware)
```bash
# Check if Dell/Lenovo/ASUS/HP adapter detects your hardware
# The app will log detection in the output window

# Look for these log messages:
# "Dell OEM adapter capability refreshed"
# "Lenovo OEM adapter capability refreshed"  
# "ASUS OEM adapter capability refreshed"
# "HP OEM adapter capability refreshed"
# Followed by: "applicable for current hardware" or "not applicable"
```

## Known Limitations & Workarounds

| Feature | Limitation | Workaround |
|---------|-----------|-----------|
| Display Brightness | DDC/CI requires supported monitor | Manual brightness via Windows Settings |
| OEM Thermal Control | Vendor-specific WMI interfaces | Uses standard thermal state from ACPI |
| Power Plan Switching | May require admin for some plans | Runs as standard user; admin only for system-level changes |
| GPU Metrics | Depends on WMI availability | Falls back to CPU-based estimates |
| False Activity Detection | Same app (browser) can be multiple activities | User can manually override via UI toggle |

## Troubleshooting

### Common Issues

1. **"Disconnected" status in UI**
   - Ensure both Service and UI projects are running
   - Check that `%LOCALAPPDATA%\Veltrix` directory exists and is writable
   - Check firewall allows named pipe traffic (pipe name: `VeltrixIpc`)

2. **No activity detected**
   - Verify foreground window is detectable (not a hidden system window)
   - Check that window title is not empty
   - Ensure process is not in the blocked list

3. **Power policy not changing**
   - Verify running as administrator (some power operations require it)
   - Check that power plan GUIDs are valid for your Windows version
   - Look at audit log for specific rejection reason

4. **Audit log not persisting**
   - Check that SQLite file has write permissions
   - Verify `%LOCALAPPDATA%\Veltrix\state.db` exists
   - Check available disk space

5. **Telemetry charts empty**
   - Wait at least 30 seconds for first data collection
   - Ensure monitoring interval is not set too low (< 1 second)
   - Check that service is collecting telemetry (look for log messages)

### Log Files
- Application logs: `%LOCALAPPDATA%\Veltrix\logs\`
- Service output: Visual Studio Output window or console output
- SQLite query: `sqlite3 %LOCALAPPDATA%\Veltrix\state.db ".schema"` to inspect database structure

## Future Enhancements (Post-Beta)
- Machine learning activity classification (incremental learning per user)
- Cloud backup/restore of preferences (opt-in only)
- Multi-user support (separate state.db per Windows user)
- Remote monitoring via web dashboard
- Integration with Windows Action Center notifications
- Battery lifecycle estimation and discharge prediction

---
**Generated**: 2024-01-15
**Project**: Veltrix & Resource Optimization Utility
**Status**: Ready for Beta Testing (Phase 4 Complete)