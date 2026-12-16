# Floating dashboard and Energy Saver feedback

For the current rail dimensions, recovery shortcuts and MSIX build, see
[Compact window and recovery](window-recovery.md).

The dashboard puts the detected activity, actual Energy Saver state and four
live metrics ahead of diagnostic text. Detailed power, brightness and agent
messages are available from the information flyout. The Energy Saver status
opens a flyout with the existing manual switch and its last agent result.

The window observes the agent's verified state. It displays a dismissible
popup on an actual transition and keeps the first observation quiet. A manual
choice stays pending until Windows reports the target or the UI wait expires.
A timeout is reported as unconfirmed. The agent can continue processing the
saved preference. The compact rail and tray use Windows notification-area
balloons, which are subject to Windows notification settings.

## Presentation

- The dashboard and sidebar share a WinUI window, one view model and one IPC
  refresh loop. The sidebar has keyboard-accessible icons and flyouts for
  Energy Saver and live metrics.
- The tray menu opens either presentation, shows Energy Saver status, toggles
  Adaptive mode, opens Settings, and exits the UI. The agent runs separately.
- Native AppWindow sizing, display work areas and title-bar dragging manage
  placement. The dashboard and sidebar store their positions separately.
  Optional edge snapping applies after a move. The Windows presenter disables
  maximization. Layout scales with the window's display.
- Desktop Acrylic is the default where supported. Settings offers a solid
  backdrop, tint strength, accent palettes, system/dark/light themes, initial
  presentation, pinning, snapping, position persistence and reduced motion.
  High contrast uses a solid surface.
  The 180 ms mode fade respects reduced motion. Window preferences are saved
  locally in `%LOCALAPPDATA%\Veltrix\window.json`.

## Implementation

- `Views/MainWindow.xaml` and `MainWindow.xaml.cs` contain the popup host,
  sidebar, tray and placement logic. `Views/WindowAppearance.cs` handles
  appearance persistence. `Views/CompactWindowChrome.cs` isolates native
  sizing and drag hit testing for the borderless rail.
- `Views/DashboardPage.xaml` and `Views/SettingsPage.xaml` provide the
  dashboard and appearance controls. `Styles/Colors.xaml` and
  `Styles/CommonStyles.xaml` centralize material and sidebar resources.
- `ViewModels/MainViewModel.cs` and `Services/NotificationService.cs` route
  confirmed status transitions and errors to the popup host. The existing
  service and Windows power-control providers are outside this UI change.

## Build and launch

Build from the repository root with the dashboard closed, or use a separate
output directory if a previous Release copy is running.

```powershell
dotnet build Veltrix.sln --configuration Release
dotnet run --project src/Veltrix.UI/Veltrix.UI.csproj --configuration Release
```

The dashboard also accepts `--sidebar`, `--minimized` and `--tray` launch
arguments for one launch without changing the saved startup preference.

## Verification on Windows 11

The Release build completed with zero warnings and errors and all 82 existing
automated tests passed. Each presentation connected to a paused agent running
against a temporary database. No power settings changed during these UI tests.
The dashboard and sidebar reported 760 × 504 and 68 × 414 logical pixels
respectively at 125% display scaling. Neither window exposed a working
maximize style. The minimized window was confirmed iconic, and tray startup
had no visible main window.

These are short per-process samples taken after startup against the paused test
agent. GPU is the busiest sampled engine for the UI process. It excludes
Desktop Window Manager and agent usage. These samples do not establish
steady-state resource savings.

| Presentation | Working set | CPU time per second | GPU engine |
| --- | --- | --- | --- |
| Dashboard | 202.8 MiB | 254.6 ms | 0.73% |
| Sidebar | 236.9 MiB | 406.4 ms | 0.03% |
| Minimized | 192.8 MiB | 0 ms | 0% |
| Tray | 191.1 MiB | 0 ms | 0% |

The desktop capture tool could not initialize, so screenshots and interactive
visual verification of dragging, flyouts, theme switching and the on-screen
Energy Saver popup are pending. Multi-monitor, high-contrast and reduced-motion
behavior were not exercised in this run.
