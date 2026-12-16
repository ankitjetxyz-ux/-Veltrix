# Window Sharing

Window Sharing is a permanent entry in Configure Apps. Its profile uses the existing profile store and can be saved, edited, disabled, and removed independently. Its editor uses the registered system-wide controls. Overview shows the current environment, the number of tiled windows, and available application icons.

## Detection and priority

The agent selects the monitor containing the foreground window. It enumerates top-level windows in z-order, uses DWM frame bounds and cloak state, and compares them with the monitor work area in per-monitor DPI coordinates. Foreground, move, size, and visibility events trigger checks. Location events are coalesced through a 110 ms timer. Existing reconciliation catches missed events. [DWM window attributes](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute) · [Win32 window events](https://learn.microsoft.com/en-us/windows/win32/winauto/event-constants)

The foreground window must belong to the candidate group. A group needs complementary edges, at least two eligible windows, and at least 76% work-area coverage. The detector tolerates small borders and gaps. The z-order check rejects tiles with substantial coverage by another eligible window in front. The scanner excludes windows on other monitors, minimized and cloaked windows, owned dialogs, and transient shell and utility UI.

The same geometry recognizes manually tiled windows. Some layouts with large gaps, substantial overlap, or small tiles can fall back to the individual app. Monitor targeting for a setting depends on its Windows provider. End-to-end timing varies by Windows and the device provider. [Microsoft guidance on inferring Snap Layouts](https://learn.microsoft.com/en-us/answers/questions/5621716/how-to-detect-when-a-user-selects-a-snap-layout-zo)

A same-monitor sharing session keeps its activation ID as focus or participants change. It retains manual overrides. Exiting sharing restores the eligible foreground app or Windows Desktop as the current environment and cancels obsolete optimization work. Missing or disabled sharing profiles preserve current settings while explicitly configured global battery rules continue. Foreground app verification has its own activation and receipt.

Settings omits the obsolete **Graphics quality** selector. The appearance store still accepts the saved value.

## Files

- **WindowSharingLayout.cs** and **WindowsApplications.Sharing.cs** implement geometry and Windows enumeration. **WindowsApplications.cs** and **WindowsApplications.Desktop.cs** integrate the event and transient-window rules.
- **ApplicationAutomation.cs** and **ApplicationExecutionBridge.Controls.cs** coordinate profile priority and system-wide capabilities. **ApplicationProfiles.cs** carries the participating windows in the dashboard snapshot.
- **DashboardPage.xaml** and its code-behind render the group. The Settings page removes the unused selector. **IpcServerService.cs** exposes read-only telemetry in Safe Mode.
- **WindowSharingLayoutTests.cs** covers deterministic layout cases including focus changes, overlap, removal, and cross-monitor placement.

## Rebuild and startup verification

Regenerable build and test output was removed from the managed artifact directory. The obsolete slot-a was removed after startup verification. Cleanup recovered 284,265,768 bytes (about 271 MiB). Source and saved settings were preserved. Slot-c is active and slot-b remains available for rollback.

The Release build completed with zero warnings and errors. All 101 unit tests and 15 integration tests passed. The isolated recovery check also confirmed that a failed build leaves the deployment pointer in place.

The deployed agent passed its protocol-15 readiness handshake in Safe Mode. The dashboard showed a visible window, IPC returned a current telemetry sample, and the catalog returned Window Sharing and four saved profiles. Windows Snap transitions, device writes, and authentication still need interactive verification. [Stop, build, and run commands](../BUILD_INSTRUCTIONS.md#rebuild-and-run-from-a-clean-stop)
