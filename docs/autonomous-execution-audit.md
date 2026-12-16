# Autonomous execution audit

## Milestone 01. Repeatable Windows Energy Saver switching

### Why earlier tests missed real changes

On Windows 11 Home Single Language 25H2, build 26200.9974, Quick Settings UI
Automation switched the Energy Saver tile to On while both
`GetSystemPowerStatus.SystemStatusFlag` and the older
`Windows.System.Power.PowerManager.EnergySaverStatus` reported Off. Modern
telemetry now subscribes to `GUID_ENERGY_SAVER_STATUS` through
`PowerSettingRegisterNotification` and retains the latest event. Earlier
Windows builds continue to use their battery-saver flag. A change on 24H2 or
later requires confirmation through the modern signal.

### Native battery automation

With the modern status signal, a DC threshold change from 30% to 100%
activated Energy Saver at 44% battery. Restoring the threshold to 30% switched
Energy Saver off. Both writes and plan reloads succeeded. On AC at 43% charge,
Windows accepted an AC change from 0% to 100%, but Energy Saver stayed off
throughout verification. The probe restored 0% and the original Off state.

The background agent now uses the verified battery path. The dashboard manual
button and Settings use saved Windows managed, Automatic, Always on, and
Always off preferences. Windows managed is the default. Automatic uses
existing activity classifications and protects sustained workloads. A
configurable activity delay and a 30-second automatic cooldown limit switching.
The session saves the original threshold in SQLite before each write and
restores it on pause, Windows managed, charger connection or normal shutdown.
It checks for changes made outside the utility and limits failed retries.
AC automatic switching remains unavailable. No elevated helper or UI
interaction is needed for the battery path.

The Release agent was tested headlessly with an isolated SQLite database and
IPC pipe. At 48% charge it started with Energy Saver Off. It confirmed On
after selecting Always on and Off after selecting Always off. Automatic
then confirmed On for a Reading application override and Off for a
Compilation override. The test changed the configured classification of the
foreground app and did not run an actual compiler workload. The status
client observed these states after 3.35 s, 2.27 s, 3.25 s and 32.65 s,
respectively. The last interval included the enforced 30-second cooldown.
An independent process confirmed the original AC/DC values of 0%/30% and
the final Off state. A separate test changed to Windows managed while the
agent owned the 100% battery threshold. The agent reported Windows managed
and Energy Saver Off. An independent process confirmed that the threshold
returned to 30%.

The final isolated Release solution build completed with zero warnings and
errors. All 67 unit tests and 15 integration tests passed. A read-only run
of the rebuilt agent completed 15 fresh status pipe connections in 182 ms
without a broken-pipe restart.

In the rebuilt UI, enable Adaptive mode, then select **Energy Saver on
battery** in Settings or use the dashboard's state-dependent Energy Saver
button. The displayed On/Off state follows the Windows notification.
The dashboard button sets Always on or Always off, and Windows managed
returns control to Windows.

### Accessibility fallback and repeatability

The top-level Quick Settings window exposed zero UI Automation descendants.
The XAML input-site child exposed the actual
`Microsoft.QuickAction.BatterySaver` tile with TogglePattern. The provider
targets only that tile in the same user's trusted Windows shell. With the
panel visible on battery, the diagnostic verified 10 of 10 alternating
On/Off transitions with the modern notification, a mean latency of 273 ms,
a maximum of 510 ms, zero retries, and the original Off state restored.
The earlier probe using the legacy flag was unverified despite the tile having
switched. The shell commands require a visible Quick Settings panel. The
agent's automated battery path works independently of this panel.

```powershell
$agent = 'src/Veltrix.Service/bin/BridgeVerification/Veltrix.Service.dll'
dotnet $agent system-control energy-saver status
dotnet $agent system-control energy-saver inspect-shell
dotnet $agent system-control energy-saver on --authorize
dotnet $agent system-control energy-saver off --authorize
dotnet $agent system-control energy-saver probe-shell --authorize
```

Keep the Quick Settings Energy Saver tile visible during the shell probe. It
requires a starting state of off and a battery reading of at least 15%. The
agent entry point is in `Hosting/PowerDiagnostics.cs`. The added files
`Hosting/EnergySaverShellController.cs` and
`Hosting/EnergySaverShellDiagnostics.cs` contain the UI Automation provider and
the repeatability probe. `Hosting/WindowsEnergySaverThreshold.cs` contains the
PowrProf AC/DC index operations. `Monitoring/EnergySaverSession.cs` handles
automation and restoration. `WindowsEnergySaverStatus.cs` supplies the
independent modern Windows status to telemetry and the dashboard. The Service
project references Windows Desktop for the UI Automation client assemblies.

## Earlier Energy Saver threshold experiment

The agent previously read the Windows Energy Saver flag through
`GetSystemPowerStatus`. Its power writes targeted schemes or configured power
modes. Microsoft's documented desktop status interfaces expose reads and
notifications. The documented charge threshold is a separate policy.

`Service/Hosting/EnergySaverDiagnostics.cs` and `PowerDiagnostics.cs` add an
explicitly authorized threshold probe. It reads both PowrProf threshold indexes,
persists the baseline before changing the current source's index, reapplies the
active scheme, polls the Windows status flag for up to five seconds and verifies
restoration. It does not wire threshold writes into automation.

On Windows 11 Home Single Language 25H2, build 26200.9974, the laptop was
charging at 71% under Balanced. Energy Saver was off. Original AC/DC threshold
indexes were 0% and 30%. The AC probe wrote 100% and reapplied Balanced, both
with native return code zero. Energy Saver stayed off. The probe restored and
read back the AC threshold of 0%. The DC threshold was untouched. The Release
agent build had zero warnings and errors. Battery-only behavior, automatic
switching, Quick Settings, and manual override have not been verified.

```powershell
dotnet build src/Veltrix.Service/Veltrix.Service.csproj -c Release -p:OutputPath=bin/BridgeVerification/
$agent = 'src/Veltrix.Service/bin/BridgeVerification/Veltrix.Service.dll'
dotnet $agent system-control energy-saver status
dotnet $agent system-control energy-saver probe-threshold 100 --authorize
```

On battery, pause Adaptive Mode and test with Energy Saver initially off and
charge between 15% and 99%. The probe tests a transition only if the actual
state differs from its target. A threshold write alone is insufficient evidence
that Energy Saver switched.

## Windows power bridge diagnostics

The diagnostic entry point in `Service/Hosting/PowerDiagnostics.cs` uses the same
`WindowsPowerPolicyCapability` as the background agent and starts without the
classifier or named-pipe server. The scheme probe uses `powercfg /getactivescheme`
for independent verification. Both probes record the baseline before writing,
print native return codes, and verify restoration. Run a probe with Adaptive
Mode paused to avoid concurrent writes.

```powershell
dotnet build src/Veltrix.Service/Veltrix.Service.csproj -c Release -p:OutputPath=bin/BridgeVerification/
$agent = 'src/Veltrix.Service/bin/BridgeVerification/Veltrix.Service.dll'
dotnet $agent system-control power list
dotnet $agent system-control power status
dotnet $agent system-control power probe-mode Battery PowerSaver --authorize
# On a machine with a second installed scheme, supply its discovered GUID.
dotnet $agent system-control power probe-scheme <installed-guid> --authorize
```

Device result. Both PowrProf and powercfg reported Balanced, the only installed
scheme. The separate legacy Power Saver scheme was therefore unavailable. The
battery-mode probe switched Best performance to Best power efficiency, verified
the configured mode, then restored and verified Best performance. Both setter
calls returned Windows error code zero. This verified the configured battery
mode. Effective policy, AC writes, a second scheme and brightness writes were
outside this probe. See Milestone 01 for the later Energy Saver implementation.

## Classification and execution follow-up

- Executable rules missed common applications and treated several distinct workloads as generic desktop activity. The service now loads an embedded application registry with executable aliases and cached product metadata. It also uses available foreground, document and playback evidence.
- An editor being open is insufficient evidence of compilation. Process ancestry and sustained compiler activity now distinguish builds from ordinary coding and preserve protection for unrelated concurrent workloads. Ordinary coding defaults to Balanced. High performance on battery requires an explicit setting and remains subject to the battery and thermal guards.
- WMI brightness failures now record the native return code or exception HRESULT. The WMI provider still requires an active compatible panel and verifies writes by reading that same panel. The power adapter reads Windows state back after execution.
- Classification changes are in the Service monitoring files and strategy registration. Power preference and guard changes are in the Core models and decision engine, with an opt-in in WinUI Settings. Brightness diagnostics are in the Windows panel provider and the Service brightness session.

Build with `dotnet build Veltrix.sln -c Release`. Run with `dotnet run --project src/Veltrix.UI/Veltrix.UI.csproj -c Release`. The existing user-session agent uses the signed-in account's Windows permissions. A denied operation remains a failure.

For a device check, record the starting settings in Windows, select Power Saver for reading, enable Adaptive mode, and foreground a PDF reader. Compare the dashboard result with the Windows power mode and `powercfg /getactivescheme`, which reports the scheme. Then switch between ordinary editor use, a sustained build, and a playing browser video. Minimize the dashboard during playback to check that the agent still classifies it. If the internal panel exposes brightness, opt in and set a distinct value for reading, check the Windows brightness slider, then disable Adaptive mode and verify restoration.

The Release build passed with zero warnings and errors. Windows native SQLite loading exceeded the path limit in the checkout, so the automated Release suites were run from a shorter temporary path. Live power switching, panel results, fan and thermal capability discovery, and CPU and memory profiling were outside this verification. The capability table records the hardware control gaps.

## Scope of this phase

The solution already has a user-session agent, a Core decision engine, a SQLite
audit/restore store, and a WinUI client. The agent is the only execution host.
Same-user IPC updates preferences and serves status. It does not dispatch
arbitrary commands or start an elevated process.

The primary gap was display execution. The legacy display provider broadcasts
brightness to every eligible monitor and can return success for an empty set
of results. It cannot safely be used as an activity executor. The new panel
provider selects one active Windows WMI instance, reads the exposed levels,
and writes only that identity.

| Capability | Detection and decision | Execution and verification | Restoration and limits |
| --- | --- | --- | --- |
| Windows power schemes | Battery, activity, manual preference, workload checks, and detected schemes | Existing PowrProf adapter sets a scheme and reads the GUID back. | Original GUID is saved before the write. External changes take precedence. |
| Windows AC/DC power mode | Mode availability and current power source inform provider selection. | Existing PowrProf user-configured mode setter and getter. | Per-source baseline is persisted and restored. Windows may apply a different effective mode. |
| Energy Saver | Modern Windows power notifications supply the observed state. | The battery threshold is written and reapplied through PowrProf. The agent verifies the actual state. AC remains Windows managed. | The agent persists and restores its original battery threshold. |
| Panel brightness | Authorized per-activity value, one active WMI monitor, exposed brightness levels. | WmiSetBrightness writes the chosen level. The agent reads the same instance and checks the value before marking success. | Exact monitor identity, original value and attempted value are saved in SQLite before the write. Restore on exit from the activity, pause, revocation or normal shutdown if the value is still owned. If a display is missing, retain recovery data. |
| External brightness and display color | Legacy DDC/CI discovery exists. | No verified autonomous provider wires these settings to the agent. | Legacy multi-display writes cannot provide reliable per-device restoration. |
| Display refresh rate | No runtime capability discovery. | Unimplemented. | No state to restore. |
| CPU and process efficiency | CPU timing and sustained user-session process samples support workload protection. | Windows scheme/mode changes affect OS policy. Legacy process controls are outside the autonomous write path. | Existing process policies are untouched. |
| GPU settings | PDH engine activity and media session signals support classification. | Telemetry only. No GPU-selection or direct GPU-power executor. | No state to restore. |
| Memory | Physical-memory telemetry. | No autonomous working-set or memory writes. | No state to restore. |
| Battery and charge limits | Win32 charging, energy saver and power source. | Power decisions react to those inputs. Charge limits require a verified OEM interface. | No charge-limit writes. |
| Thermal, fan and OEM profiles | OEM adapter drafts exist. Hardware and firmware support are unverified. | Outside the autonomous write path. | No fan, firmware or thermal writes. |
| Startup and privileged operations | User-session host can run independently of the dashboard. | Automatic installation or elevation is not wired. | No new startup registrations or elevated components. |

## Authorization and operation

A fresh profile starts with Adaptive mode off. Turning it on authorizes the
existing power path. Existing saved preferences retain their selections.
Brightness is a separate opt-in under Settings. Leave the brightness field
blank for an activity to preserve the current setting. A saved value from
10 to 100 is rounded to the nearest supported level in that range.

The agent reconciles brightness independently of power, at a bounded sampling
cadence. It records the exact target and reported result, including an
unverified write or denied access. A conflict on the managed display stops
repeated writes for that activity setting. Polling and same-user IPC continue
without the dashboard.

## Verification and next phase

Added fake-provider tests for persistence before write, quantization, verified
read-back, an acknowledged write with unchanged hardware, and preserving an
external change. These tests do not call Windows hardware APIs.

Build and tests were not run under the user's existing source-only instruction.
No hardware was changed or verified during development. On Windows, rebuild and
restart both components, enable automatic brightness in Settings, assign Reading
a value such as 35%, and open a PDF reader. Compare the reported value with the
Windows brightness slider. Pause Adaptive mode and verify restoration. For a
conflict check, adjust the slider while a reading target is active and verify
that the agent preserves the adjustment.

The next execution increment requires verified device-level discovery and
persistent capability records, then per-monitor DDC/CI brightness or
process efficiency with exact read-back and restoration. Color, refresh rate,
GPU preferences, OEM controls and broad first-run discovery remain open.
