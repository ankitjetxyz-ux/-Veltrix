# Implementation audit

The WinUI shell has Dashboard, Activity, Telemetry and Settings pages. The normal backend is the separate .NET host. Its monitoring loop samples Windows capabilities, classifies foreground activity, evaluates strategies, and writes SQLite records. Named-pipe IPC supplies data to the UI. The excluded DashboardService is an abandoned duplicate of this flow.

| Feature | Baseline status | Evidence and gaps |
| --- | --- | --- |
| Solution | Partial | Root solution skips UI and tests and has duplicate mappings. Both solution files map WinUI to Any CPU. |
| Dashboard and history | Partial | System metrics come from IPC. Current activity, latest decision and recent decisions are never populated on Dashboard. Activity and Telemetry have dedicated history pages. |
| Automation preferences | Partial | IPC persists settings. Monitoring only loads them during startup. Dashboard writes the toggle twice. |
| Foreground detection | Partial | GetForegroundWindow requires an interactive session. The host also supported Session 0. Foreground telemetry references an undefined preferences variable. |
| Classifier and decision engine | Partial | Strategies and validation exist. Broad regexes use sensitive context and can misclassify generic runtimes. Strategies have no concurrent workload arbitration. |
| CPU and memory | Partial | Windows counters and memory status are present. Memory is queried repeatedly through WMI. |
| Battery | Partial | WMI charging state is incorrectly used to infer AC power. |
| GPU and thermal | Mocked | GPU uses one arbitrary counter instance. Thermal falls back to CPU utilization. |
| SQLite | Partial | Preferences, audit, telemetry and restoration schemas exist. Monitoring writes duplicate decisions and the telemetry cadence is tied to policy changes. |
| IPC | Partial | Request dispatch exists. Mutation endpoints do not share the decision validator or capture a verified baseline. |
| Power, display and process controls | Unverified | Windows adapters exist. Process CPU accounting uses cumulative time. Actual hardware support and readback need device testing. |
| Restoration | Mocked | The automatic writer stores preset defaults instead of a measured baseline. |
| OEM controls | Unverified | Adapters and discovery exist. Device-specific behavior requires supported vendor interfaces and hardware validation. |
| Browser media context, process trees and verified recovery | Planned | Require additional evidence sources and integration tests. |
| Git status | Unverified | The workspace has no .git entry and git status fails. |

The first delivery uses the existing host as a standalone interactive-session agent and publishes dry-run decisions. Real settings changes require validated readback and restoration.

## Dry-run implementation

- Both solution files now build all five projects and map WinUI to x64.
- The existing .NET host runs separately in the interactive user session. Its
  only IPC clients are processes running as the same user. Status reads the
  latest completed sample instead of starting a new telemetry capture.
- Foreground rules use process identity by default. Optional titles are read
  only when enabled. No title or command line is stored by the monitoring loop.
- The agent uses `GetSystemTimes`, `GlobalMemoryStatusEx`,
  `GetSystemPowerStatus`, `GetForegroundWindow` and `GetLastInputInfo`.
  It discovers existing standard power schemes with `PowerEnumerate`.
- A concurrent process is protected after two consecutive intervals at 25% of
  one logical CPU or greater. Plans then retain only a valid display proposal.
  GPU-only activity, process ancestry, and actual media playback need additional signals.
- SQLite keeps decision transitions and periodic telemetry. History retention
  runs hourly. Audit records with linked restoration entries are preserved.
- The dashboard reads live status, links to history, telemetry and settings, and saves preview changes
  through a single acknowledged IPC request. Action and restore requests return
  unavailable during this phase.

Build and run commands are in [BUILD_INSTRUCTIONS.md](../BUILD_INSTRUCTIONS.md).

## Verification and remaining work

| Check | Result |
| --- | --- |
| Debug solution | All five projects built with zero warnings and errors from the original Windows workspace. |
| Release solution | All five projects built with zero warnings and errors from the original Windows workspace. |
| Unit tests | 63 passed, including the reading-with-concurrent-work regression. |
| Windows integration tests | 15 passed, including a completed dry-run sample from the agent. |
| Agent IPC | A live Windows process returned CPU and memory telemetry and audit history. Disabling preview took effect on the next monitoring cycle without a restart. |
| WinUI launch | The rebuilt dashboard window opened and responded. |
| Original workspace | WinUI intermediate files use a shorter generated path and a separate state file to prevent MSB3073 during the second XAML pass. |

New files are this audit and `src/Veltrix.Service/Monitoring/ProcessWorkloadSampler.cs`.
Changes cover both solutions, the README and build guides, Core activity and decision
models, Windows power and telemetry adapters, the agent host, monitoring, IPC and
SQLite storage, the dashboard bindings and startup resources, and the unit and
integration fixtures. The WinUI resources reuse the existing Colors and CommonStyles
dictionaries in place of the malformed draft dictionaries.

The next implementation step is a single supported power-scheme action using
the exact current scheme GUID as a restoration baseline. Persist the baseline
before writing, verify the selected scheme by reading it back, and verify
restoration after a failed write, preview disable, and agent shutdown.
Hardware-specific brightness, verified GPU and thermal telemetry, media-session
detection, and OEM controls remain pending. This preview is the foundation for
the MVP described in the brief.

### Agent resource sample

A 20-second Debug sample on this Windows host after five seconds of warm-up,
with the dashboard closed, averaged 0.23% of one logical CPU. The final and
peak working sets were both 49.9 MiB. This is a single host sample, with
no comparison against earlier builds or workload-specific benchmark.

### Windows API references

- [GetSystemTimes](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes)
- [GlobalMemoryStatusEx](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex)
- [GetSystemPowerStatus](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getsystempowerstatus)
- [GetLastInputInfo](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlastinputinfo)
- [PowerEnumerate](https://learn.microsoft.com/en-us/windows/win32/api/powrprof/nf-powrprof-powerenumerate)

### Dashboard refinement

The primary view uses the supplied dashboard reference: one Adaptive mode
switch, the live agent state and decision explanation, four responsive metric
cards, and footer links. A back button returns from each detail page.
Unavailable measurements are labeled in the dashboard. Charging is reported
from the collected battery status. Settings save the edited values and show
the agent's acknowledgement. Fresh profiles have window-title collection off.

WinUI now generates XAML output under `obj/xaml/<platform>/<configuration>`.
A separate XAML state file prevents the existing compiler cache from reusing
generated files at the old location.

The Windows desktop check passed with an isolated agent and SQLite database.
It verified the live dashboard, pause and resume, Settings save, and round-trip
navigation to Settings, History, and Telemetry.

### Live power schemes

The agent applies validated Windows power schemes while Adaptive mode is on.
It saves the original GUID before changing a scheme and verifies the active
GUID before logging success. It restores its managed scheme when an activity
no longer requests it, Adaptive mode is paused, or the agent stops normally.
Unavailable schemes and failed writes are reported. Display and background
proposals remain informational. History filters start blank and charts use
the timestamps and measurements actually recorded by the agent.
