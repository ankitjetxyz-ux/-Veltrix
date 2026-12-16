<div align="center">

<img src="src/Veltrix.UI/Assets/Veltrix.svg" alt="Veltrix logo" width="92">

# Veltrix

**Performance that follows you.**

</div>

Veltrix adapts Windows performance, power, display, audio, and application protection to your preferences. It combines real-time hardware monitoring, application-based automation, and window management in a compact Midnight Violet dashboard.

[Download Veltrix](https://github.com/ankitjetxyz-ux/Veltrix/releases) · [Setup Guide](docs/release/Setup%20Guide.html) · [User Guide](docs/release/User%20Guide.html)

## Dashboard

![Veltrix Home showing live telemetry and the agent connection on Windows](docs/screenshots/dashboard.png)

## What you can do

- View live and historical CPU, GPU, memory, battery, disk, and network readings where available.
- Save profiles for applications, the Windows desktop, and side-by-side window layouts.
- Automate supported Windows power modes, Energy Saver, brightness, audio, and window controls, with read-back and manual overrides.
- Require Windows Hello on supported Windows 11 systems before interacting with a protected app window.
- Run the agent in your signed-in Windows session with the dashboard minimized or hidden.

## Install

Use the self-contained x64 installer on Windows 10 22H2 or Windows 11. Setup installs for the current user and starts the agent when you open the dashboard. Supported controls depend on Windows, drivers, and hardware. Select **Settings → Automation → Active** when you want Veltrix to apply your profiles automatically.

The installer upgrades an existing Adaptive Computing installation in place and reuses its saved data. See the [upgrade and permissions guide](docs/release/Setup%20Guide.html#upgrade).

## Develop

Build with the x64 .NET 10 SDK using the version in [global.json](global.json). From the source directory:

```powershell
.\scripts\veltrix.ps1 Recover -SelfContained
.\scripts\veltrix.ps1 Test
.\scripts\veltrix.ps1 Start
```

See [build and release commands](BUILD_INSTRUCTIONS.md), [architecture](docs/architecture/README.md), [contributing](CONTRIBUTING.md), [security](SECURITY.md), and the [changelog](CHANGELOG.md).

Veltrix is licensed under the [MIT License](LICENSE).