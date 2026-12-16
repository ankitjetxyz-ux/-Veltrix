# Application switching, verification, and window behavior

## Switching and execution

Foreground detection and profile discovery used different keys when Windows supplied a package identity for an executable saved by path. A profile lookup could miss even while the dashboard showed the correct app. An inventory-cache write and the verification availability check could also block the execution loop. A new window of the same app could inherit retry limits or readback state from the previous window.

The agent now matches a path and package identity when the saved executable identifies a single app. It preserves different package app IDs that share an executable. The Windows foreground hook remains active during normal operation, with reconciliation for missed events. Temporary utility, shell, and authentication windows preserve the previous activation. A genuine switch cancels obsolete work, and the write guard checks the current activation, target window, and saved profile before dispatch.

Verification availability and history persistence run off the execution path. History uses a bounded queue. Activation observation, configuration lookup, and publication times are recorded alongside existing provider operation durations. Individual foreground response and device-write timings still need measurement on the target computer.

Brightness and independent controls can run alongside the ordered power operations. A saved power plan takes precedence over a conflicting legacy power mode. Energy Saver uses the existing Windows provider and readback and remains distinct from power mode and power-plan selection. Per-activation manual overrides and stored profiles remain separate. Unconfigured apps preserve current settings by default. The existing baseline option can apply its configured brightness, power, and Energy Saver values.

## Native verification

The agent calls Windows User Consent Verifier with an owner window that stays hidden. Windows displays the prompt and selects the available verification method. The utility receives a verification result and uses it to gate the saved profile. This is convenience protection for the profile’s execution. Windows does not prevent other access to the protected application. [Windows User Consent Verifier interop](https://learn.microsoft.com/en-us/windows/win32/api/userconsentverifierinterop/nf-userconsentverifierinterop-iuserconsentverifierinterop-requestverificationforwindowasync)

## Window behavior

The expanded dashboard uses native window borders for resizing and retains a draggable title area. The navigation rail collapses its labels at narrow widths. Expanded size and compact position are persisted separately. Edge snapping is optional, and monitor changes clamp the window into the available work area. Settings includes **Reset Window Position**.

## Validation

The Release agent and dashboard compiled with zero warnings and errors. The isolated run passed 96 unit tests and 15 integration tests. The new tests cover path-to-package matching and preserving separate apps when they share an executable. Existing tests cover obsolete writes, provider readback, brightness overrides, Energy Saver reconciliation, and recovery IPC. Live switching, Windows verification, device writes, and multi-monitor movement remain to be checked interactively.

Changed code includes the agent’s application automation, identity resolution, native verification, and execution bridge. The dashboard changes cover window chrome, appearance persistence, and Settings. The recovery script adds a managed dashboard shutdown option. See the [stop, build, and run commands](../BUILD_INSTRUCTIONS.md#rebuild-and-run-from-a-clean-stop).
