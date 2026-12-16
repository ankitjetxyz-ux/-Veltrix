# Build, run, and release Veltrix

Use PowerShell on 64-bit Windows 10 22H2 or Windows 11. Install the x64 .NET 10 SDK from the feature band in `global.json`. Install Inno Setup 6 when packaging the Windows installer. The self-contained build includes the .NET Desktop and Windows App SDK runtimes.

## Build and run

From the source directory:

```powershell
$build = 'D:\Veltrix-artifacts\build'

# Stop the installed dashboard and agent before starting a development copy.
.\scripts\Installed.ps1 Stop
.\scripts\veltrix.ps1 Preflight -ArtifactsPath $build -SelfContained
.\scripts\veltrix.ps1 Clean -ArtifactsPath $build -Confirm:$false
.\scripts\veltrix.ps1 Recover -ArtifactsPath $build -SelfContained
if ($LASTEXITCODE -ne 0) { throw 'Veltrix build or deployment validation failed.' }

.\scripts\veltrix.ps1 Test -ArtifactsPath $build
if ($LASTEXITCODE -ne 0) { throw 'Veltrix tests failed.' }
.\scripts\veltrix.ps1 Start -ArtifactsPath $build
```

The build uses a repository-owned work area and validated deployment slots. `Clean` only removes regenerable working files. `Recover` publishes both binaries and validates their inventory before selecting a slot. Set `VELTRIX_ARTIFACTS_PATH` to avoid repeating the path. Use `-Offline` only when the NuGet cache already contains the required packages.

To stop a development deployment, run `.\scripts\veltrix.ps1 Stop -ArtifactsPath $build -CloseDashboard`. To restart the installed app, run `.\scripts\Installed.ps1 Restart`. For a single build-and-run command, use:

```powershell
.\scripts\Installed.ps1 Rebuild -ArtifactsPath $build
```

Use `-InstallPath` when the installed location differs from the Windows uninstall registry entry. Exit another running deployment from its own tray menu before starting Veltrix.

## Package and release

```powershell
.\scripts\Package-Release.ps1 -ArtifactsPath $build `
    -Compiler 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe' `
    -OutputPath 'D:\Veltrix-artifacts\releases\1.2.0'
```

This produces the x64 installer, ZIP with both offline guides, and SHA-256 checksums. Packaging checks the selected deployment and binary versions. See [GitHub publication](docs/GITHUB_PUBLICATION.md) for source and release uploads.

## Diagnose and recover

Run `.\scripts\veltrix.ps1 Doctor -ArtifactsPath $build` for runtime, deployment, and agent status. To investigate a startup problem with inspection-only mode, stop the deployment and run `Start -SafeMode`. Use `Rollback` to select the previous validated slot. Stop the current agent before switching slots.

Fresh installations store data under `%LOCALAPPDATA%\Veltrix`. An existing Adaptive Computing data directory is adopted in place if the Veltrix directory is absent. Preserve the database and matching SQLite sidecars when making a backup.