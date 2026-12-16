# Compact window and recovery

See [Energy Saver reconciliation and sidebar navigation](energy-saver-reconciliation.md)
for the current navigation and transition behavior.

## Window behavior

- The glass rail is 48 × 560 logical pixels and fits the display work area on
  smaller screens. A dedicated drag strip sits above the controls. Expanded
  mode uses the same material, plus focusable Windows-style Minimize and Close
  buttons. The native presenter disables maximization and title-bar double-click
  maximization is suppressed.
- Expansion and collapse move and resize the existing HWND over 280 ms and
  230 ms, respectively. The transition interpolates the tinted surface corners
  and crossfades the panels at fixed widths. Windows and application
  reduced-motion preferences skip it. The window expands inward from the
  sidebar's side of the monitor and returns to its remembered sidebar anchor.
  Cross-monitor moves skip the morph. Display changes fit the window into an
  available work area.
- The sidebar uses compact, screen-aware flyouts for Energy Saver, live system
  readings, available display and thermal status, history, and settings.
  Unavailable readings are labeled, and history and telemetry open their
  existing live pages.
- Close keeps the dashboard resident by default. Settings can restore ordinary
  close-to-exit behavior. Tray Exit explicitly closes the UI and releases its
  hotkeys. The independent agent keeps its configured policy, including its
  existing restoration on normal agent shutdown.
- The existing tray menu uses the application's own icon. Double-click restores
  the current presentation, and launching the executable again redirects to
  the existing dashboard process through Windows App SDK activation. Activation
  does not start another agent.

## Shortcuts

| Default | Operation |
| --- | --- |
| Ctrl+Alt+A | Show or hide the current presentation |
| Ctrl+Alt+D | Open the expanded dashboard |
| Ctrl+Alt+S | Open the compact sidebar |

Settings accepts two or three of Ctrl, Alt and Shift plus a letter, digit or
F1–F11. A blank entry disables that action. Windows registers shortcuts for
the existing window even while it is hidden. Invalid combinations and
registration conflicts are shown in Settings.

## Energy Saver

The in-window notification now has a Controls action. It opens the actual
Windows state, the agent's current preference and result, and the same manual
command used by the dashboard and sidebar flyouts. Desktop notifications
restore the existing window when clicked. Automatic battery execution stays
in the background agent, independent of feature visibility and the window
transition. Automatic AC control remains unavailable.

## Build and package

From the repository root in PowerShell:

```powershell
$out = "$env:TEMP\Veltrix-Recovery"
dotnet build Veltrix.sln -c Release --artifacts-path $out
```

Run the agent separately if it is not already running, then open the UI:

```powershell
# Terminal 1, only when an agent is needed
& "$env:TEMP\Veltrix-Recovery\bin\Veltrix.Service\release_win-x64\Veltrix.Service.exe"
# Terminal 2
& "$env:TEMP\Veltrix-Recovery\bin\Veltrix.UI\release_win-x64\Veltrix.UI.exe"
```

An unpackaged launch can also take `--sidebar`, `--minimized` or `--tray`
when starting its first instance. To rebuild into the same output folder,
choose **Exit** from the tray menu so Windows releases the loaded DLLs.

Build an unsigned, self-contained x64 package without installing it:

```powershell
dotnet build src/Veltrix.UI/Veltrix.UI.csproj -c Release --artifacts-path "$env:TEMP\Veltrix-Msix" -p:WindowsPackageType=MSIX -p:GenerateAppxPackageOnBuild=true -p:WindowsAppSDKSelfContained=true -p:SelfContained=true -p:AppxBundle=Never
```

The manifest contains the **Veltrix** name, publisher, icons and
desktop executable. The OS registers that entry for Start and Windows Search
after installation of a signed package. The existing single-project package
contains the UI. Agent deployment remains separate.

## Files

- New `Views/WindowHotkeys.cs`, the brand icon and three package PNG logo
  resources in `Assets`, and this development report.
- Updated `App.xaml.cs`, `Views/MainWindow.xaml` and its code-behind,
  `Views/CompactWindowChrome.cs`, `Views/WindowAppearance.cs`,
  `Views/SettingsPage.xaml` and its code-behind, `Views/DashboardPage.xaml`,
  `Styles/CommonStyles.xaml` and `ViewModels/MainViewModel.cs`.
- Updated packaging metadata in `Veltrix.UI.csproj` and
  `Package.appxmanifest`.
- Updated `BUILD_INSTRUCTIONS.md` for tray exit and rebuild behavior. The
  earlier `docs/floating-ui.md` links to this refinement.

## Validation scope

The Release solution compiled with zero warnings and errors. The unsigned x64
MSIX built and its archive contained the Windows Start entry, full-trust
executable, and package artwork. The package build emitted one warning for
missing optional symbol-package tooling (`mspdbcmf.exe`).
Live window behavior, shortcut activation and conflicts, installed Start
menu discovery, animation smoothness, connected telemetry and notifications,
and Energy Saver switching remain for manual verification. No application
was launched, no package was installed or published, and no Windows power
settings were changed for these checks.
