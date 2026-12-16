# Energy Saver reconciliation and sidebar navigation

## What caused the interruption

A brief switch to an unknown or neutral application could return the managed
battery threshold to its original value immediately. Subsequent samples could
then interpret a short status change as a manual override. After two failed
writes, automation also stopped retrying the same condition.

The monitoring loop now confirms a foreground change over at least three
seconds before replacing the current activity. Workload protection uses fresh
samples during that time. Neutral activities keep the managed setting, and
automatic power-mode changes yield while managed Energy Saver is active on
battery. Pausing Adaptive mode, switching to Windows managed, and connecting
AC still restore the original battery threshold.

## Execution and rules

- The dashboard manual action saves the new preference through a single IPC
  request. It displays a pending label immediately. A changed explicit
  preference can be reconciled before the agent samples the foreground app
  or GPU. An already matching state completes without a write.
- Windows power notifications wake the agent for saver status, AC/DC and
  charge changes, resume, and session presence. Periodic reconciliation
  continues as a fallback. The dashboard, rail, tray and Energy Saver page
  use one observable Windows status. A verified transition completes
  immediately. The previous 30-second activity cooldown was removed.
- The Energy Saver page saves the mode, optional battery breakpoints, battery
  and activity rules, and external-change policy. The agent applies low-charge
  safety rules first, then explicit modes, breakpoints, battery rules and
  activity rules. A jump from 32% to 29% crosses a 30% breakpoint, and the
  resulting direction is held until a separate Off threshold is reached.
  Breakpoints are off for existing profiles until enabled.
- The agent rechecks battery source, the active plan and the latest saved
  preference before committing a write. It verifies changes through the
  Windows status signal and delays failed retries between 15 and 120 seconds.
  External changes to a managed setting can pause automation until the next
  applicable condition, for a configured time, or until Resume is selected.
  The override policy is persisted. An active override is session-local.
- The existing provider uses Windows power settings without adding elevation
  or a privileged helper. Windows 11 24H2 and later use the modern Energy
  Saver signal. Earlier Windows versions use the Battery Saver status signal.
  Hardware and Windows policy still determine whether a write succeeds.

## Navigation

The sidebar routes CPU, GPU, battery, cooling, history and settings directly
to expanded pages. Energy Saver keeps its small manual flyout and opens the
expanded configuration page from there. Adaptive Mode and Hide stay in the
sidebar. The window prepares destination content on the existing frame before
its 210 ms expansion. Collapse is 180 ms. Reduced-motion preferences apply.
Later requests replace the destination without restarting the animation or
the IPC connection.

## Files

- New `Core/Models/EnergySaverRules.cs`,
  `Service/Monitoring/ActivityStabilizer.cs`,
  `UI/Views/EnergySaverPage.xaml` and its code-behind, and
  `Tests/State/EnergySaverSwitchingTests.cs`.
- Updated the Core preference and protocol models, Windows status monitor,
  Service monitoring, threshold provider, IPC server and project configuration.
- Updated UI IPC, dashboard view model, main window, dashboard, and telemetry
  page and view model.

## Build and launch

```powershell
$out = "$env:TEMP\Veltrix-Reconcile"
dotnet build Veltrix.sln -c Release --artifacts-path $out
# In separate PowerShell windows, after exiting any older dashboard and agent:
& "$out\bin\Veltrix.Service\release_win-x64\Veltrix.Service.exe"
& "$out\bin\Veltrix.UI\release_win-x64\Veltrix.UI.exe"
```

Start the matching agent and UI because this change updates their local
protocol. Open **Energy Saver settings** from the Energy Saver control.

## Validation and limits

The Release solution built with zero warnings and errors. All ten targeted
regression tests passed. They use a fake threshold provider, simulated telemetry,
and an explicit clock. They cover rapid app changes, stable activity
transitions, skipped percentages, repeated crossings, manual requests,
superseded writes, retries, external overrides and restoration. No Windows
settings were changed for verification. Live latency, real-device transitions,
and animation smoothness require manual verification.

Plugged-in Energy Saver remains Windows managed. Automatic AC execution and
cross-manufacturer hardware coverage remain unverified. The diagnostic Quick
Settings fallback remains a separate explicit user-session operation.

Windows APIs used for the wake-up signals are described in
[Power setting GUIDs](https://learn.microsoft.com/en-us/windows/win32/power/power-setting-guids)
and [PowerRegisterSuspendResumeNotification](https://learn.microsoft.com/en-us/windows/win32/api/powerbase/nf-powerbase-powerregistersuspendresumenotification).
