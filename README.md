<div align="center">

# Veltrix

### Performance that follows you.

An intelligent, context-aware Windows utility that automatically adapts system performance, power consumption and user experience to your active applications.

![Version](https://img.shields.io/badge/Version-1.1.1-8B5CF6)
![Platform](https://img.shields.io/badge/Platform-Windows%2011-0078D4)
![Architecture](https://img.shields.io/badge/Architecture-x64-blue)
![Language](https://img.shields.io/badge/Language-C%23-512BD4)
![Framework](https://img.shields.io/badge/Framework-WinUI%203-purple)
![Connectivity](https://img.shields.io/badge/Connectivity-Offline-green)

[Download](#download-veltrix) • [Installation](#installation-guide) • [Features](#key-features) • [Architecture](#system-architecture) • [Documentation](#documentation)

</div>

---

## About Veltrix

Veltrix is an adaptive computing and resource optimization utility designed for Windows laptops.

Modern computers are used for a wide range of activities, including programming, documentation, entertainment, gaming and computationally intensive workloads. However, conventional system settings remain largely static unless users manually adjust them.

Veltrix addresses this limitation by introducing an application-aware automation system that dynamically applies user-defined configurations based on the active application and computing environment.

Instead of repeatedly adjusting brightness, audio, power settings and performance preferences, users can configure their applications once and allow Veltrix to manage supported settings automatically.

Veltrix is designed to operate locally without requiring cloud-based processing.

## Key Features

| Feature | Description |
|---|---|
| Application-Based Automation | Automatically applies configured settings when an application becomes active. |
| Dynamic Application Discovery | Discovers installed applications for individual configuration. |
| Brightness Management | Applies application-specific display brightness preferences on supported displays. |
| Audio Management | Automatically adjusts supported audio settings. |
| Power Management | Applies supported Windows power configurations. |
| Energy Saver | Provides Energy Saver management where supported by Windows. |
| Performance Optimization | Adapts supported performance policies according to configured preferences. |
| Real-Time Telemetry | Monitors CPU, GPU, memory and battery information. |
| Desktop Profiles | Supports configurations for desktop usage. |
| Window Sharing Profiles | Supports configurations for compatible side-by-side application layouts. |
| Application Access Protection | Provides application access protection using supported Windows authentication mechanisms. |
| Background Automation | Performs monitoring and automation through a background agent. |
| Hardware Capability Detection | Identifies supported system controls and hardware capabilities. |
| Offline Operation | Performs core automation locally without requiring an internet connection. |

## Download Veltrix

Current version: **1.1.1**

| Download | Description |
|---|---|
| [Windows x64 Installer](https://github.com/ankitjetxyz-ux/-Veltrix/raw/main/1.1.1/AdaptiveComputing-1.1.1-x64-Setup.exe) | Recommended installation package |
| [Windows x64 ZIP](https://github.com/ankitjetxyz-ux/-Veltrix/raw/main/1.1.1/AdaptiveComputing-1.1.1-Windows-x64.zip) | Alternative distribution package |
| [Setup Guide](1.1.1/Setup%20Guide.html) | Detailed installation documentation |
| [User Guide](1.1.1/User%20Guide.html) | Application usage documentation |
| [SHA256 Checksums](1.1.1/SHA256SUMS.txt) | Download integrity verification |
| [Release Directory](1.1.1/) | Complete version 1.1.1 distribution |
| [GitHub Releases](https://github.com/ankitjetxyz-ux/-Veltrix/releases) | Published releases |

The version 1.1.1 distribution retains AdaptiveComputing in its package filenames as part of the previous product branding.

## System Requirements

| Component | Requirement |
|---|---|
| Operating System | Windows 11 |
| Processor Architecture | x64 |
| Device | Compatible Windows laptop or computer |
| Internet Connection | Required for downloading; not required for core offline automation |
| Permissions | Administrator permissions may be required during installation or for certain system operations |
| Hardware Support | Depends on device capabilities, drivers and manufacturer restrictions |

Not every hardware or system control is available on every Windows device.

## Installation Guide

### Method 1: Windows Installer (Recommended)

1. Download the Windows x64 installer from the download section.
2. Locate AdaptiveComputing-1.1.1-x64-Setup.exe in your Downloads folder.
3. Verify the downloaded file using the provided SHA256 checksum.
4. Double-click the installer.
5. Review and approve the Windows permission prompt if required.
6. Follow the installation wizard.
7. Complete the installation.
8. Search for Veltrix in the Windows Start menu.
9. Launch the application.
10. Verify that the background agent is connected and operational.

If Windows displays a security warning, verify the source, checksum and available digital signature before deciding whether to proceed.

### Method 2: ZIP Distribution

1. Download the Windows x64 ZIP package.
2. Extract the entire archive using Windows Extract All or another archive utility.
3. Open the extracted directory.
4. Read the included setup documentation.
5. Follow the package-specific installation or launch instructions.
6. Keep all required runtime files and dependencies together.

Do not run individual executable files directly from inside the compressed archive.

## Initial Configuration

After installing Veltrix, follow these steps to configure application-based automation.

### 1. Launch Veltrix

Open Veltrix from the Windows Start menu.

The dashboard provides access to system information, application configurations and supported optimization controls.

### 2. Verify Background Agent

Ensure that the application is connected to its background agent.

The agent is responsible for monitoring active applications, evaluating configured profiles and applying supported system settings.

### 3. Discover Applications

Navigate to the Edit Apps section.

Veltrix discovers installed applications and allows users to create individual application profiles.

### 4. Configure Application Settings

Select an application and configure the available preferences, such as:

- Display brightness
- Audio volume
- Windows power configuration
- Energy Saver preferences
- Supported performance settings
- Display preferences
- Application access protection

Available controls depend on the operating system and hardware capabilities.

### 5. Save Settings

Save the application configuration.

Repeat this process for other applications that require individual optimization profiles.

### 6. Enable Automation

Ensure that global automation is enabled.

Veltrix monitors the active application and applies its configured profile when appropriate.

### 7. Configure Desktop and Window Sharing

Configure desktop preferences and supported window-sharing profiles if required.

Window-sharing profiles are intended for compatible side-by-side application layouts rather than ordinary overlapping windows.

### 8. Verify Automation

Switch between two configured applications and observe whether the supported settings change according to their respective profiles.

## Example Application Profiles

The following configurations are illustrative. Users can customize them according to their own requirements.

| Activity | Brightness | Power Preference | Energy Saver |
|---|---:|---|---|
| PDF Reading | 35% | Efficiency | On |
| Programming | 55% | Balanced | Optional |
| Video Streaming | 65% | Balanced | Optional |
| AI/ML Training | 50% | Performance | Off |
| Gaming | 80% | Performance | Off |
| Desktop Usage | 40% | Efficiency | On |

These are example preferences, not mandatory or guaranteed hardware configurations.

## How Veltrix Works

Veltrix continuously observes the computing environment and evaluates the currently active application.

When a configured application becomes active, the automation engine retrieves its profile, evaluates available system capabilities and applies supported settings.

```mermaid
flowchart TD
    A[User Opens Application] --> B[Foreground Application Detection]
    B --> C[Application Profile Lookup]
    C --> D{Configured Profile Available?}
    D -->|Yes| E[Load User Preferences]
    D -->|No| F[Preserve Existing Settings]
    E --> G[Hardware and Capability Validation]
    G --> H[Apply Supported System Controls]
    H --> I[Monitor System State]
    I --> B
    F --> B
```


<img width="1917" height="998" alt="image" src="https://github.com/user-attachments/assets/25a2bdf0-befe-4ee5-a80b-aa240739b181" />
<img width="1916" height="995" alt="image" src="https://github.com/user-attachments/assets/00cdb42e-882c-42f9-8ef6-39f01fa5a7b3" />
<img width="1917" height="1020" alt="image" src="https://github.com/user-attachments/assets/3d72342b-e24a-416e-b501-62f1ed041fd0" />


## System Architecture

Veltrix uses a modular architecture that separates the user interface, background monitoring, decision-making and hardware interaction.

```mermaid
flowchart TD
    U[User] --> UI[Veltrix WinUI 3 Interface]
    UI <-->|Inter-Process Communication| S[Veltrix Background Agent]
    S --> M[Application and Workload Monitoring]
    S --> P[Application Profile Management]
    M --> D[Automation and Decision Engine]
    P --> D
    D --> C[Capability Validation]
    C --> W[Windows System Controls]
    W --> H[Supported Hardware]
    S --> DB[(Local SQLite Storage)]
    S --> T[System Telemetry]
    T --> UI
```

### Architecture Components

| Component | Responsibility |
|---|---|
| Veltrix.UI | User interface, dashboards and application configuration |
| Veltrix.Service | Background monitoring, automation and system interaction |
| Decision Engine | Evaluates preferences and automation policies |
| Capability Registry | Identifies supported system operations |
| IPC Layer | Communication between the interface and background agent |
| Local Storage | Stores configuration and application preferences |
| Telemetry System | Collects available system resource information |
| Veltrix.Tests | Automated testing and validation |

## Technology Stack

| Technology | Purpose |
|---|---|
| C# | Primary programming language |
| .NET | Application and service runtime |
| WinUI 3 | Windows desktop user interface |
| Windows App SDK | Native Windows application capabilities |
| XAML | User interface layouts and styling |
| SQLite | Local data storage |
| Windows APIs | System monitoring and supported system controls |
| IPC | Communication between application components |
| PowerShell | Development and automation scripts |
| Git LFS | Large release binary management |
| GitHub | Source control and distribution |

## Project Structure

```text
Veltrix/
├── .github/
├── 1.1.1/
│   ├── AdaptiveComputing-1.1.1-Windows-x64.zip
│   ├── AdaptiveComputing-1.1.1-x64-Setup.exe
│   ├── Licenses/
│   ├── LICENSE
│   ├── SHA256SUMS.txt
│   ├── Setup Guide.html
│   └── User Guide.html
├── docs/
├── installer/
├── scripts/
├── src/
│   ├── Veltrix.Service/
│   ├── Veltrix.UI/
│   └── Veltrix.Tests/
├── .gitattributes
├── .gitignore
├── BUILD_INSTRUCTIONS.md
├── CHANGELOG.md
├── CODE_OF_CONDUCT.md
├── CONTRIBUTING.md
├── Directory.Build.props
├── global.json
├── LICENSE
├── README.md
├── SECURITY.md
└── Veltrix.sln
```

## Building from Source

### Prerequisites

- Windows development environment
- Visual Studio with the required .NET and Windows application development workloads
- .NET SDK version specified in global.json
- Windows App SDK dependencies
- Git
- Git LFS for downloading release binaries

### Clone the Repository

```powershell
git lfs install
git clone https://github.com/ankitjetxyz-ux/-Veltrix.git
cd .\-Veltrix
```

### Restore Dependencies

```powershell
dotnet restore Veltrix.sln
```

### Build the Application

Open Veltrix.sln in Visual Studio, select the appropriate x64 configuration and follow the repository-specific build instructions.

Refer to [BUILD_INSTRUCTIONS.md](BUILD_INSTRUCTIONS.md) for the complete development environment, build, packaging and execution procedures.

## Verify Download Integrity

Open PowerShell in the directory containing the downloaded installer.

```powershell
Get-FileHash ".\AdaptiveComputing-1.1.1-x64-Setup.exe" -Algorithm SHA256
```

Compare the generated hash with the corresponding value in [SHA256SUMS.txt](1.1.1/SHA256SUMS.txt).

For the ZIP package:

```powershell
Get-FileHash ".\AdaptiveComputing-1.1.1-Windows-x64.zip" -Algorithm SHA256
```

Only proceed if the calculated checksum matches the published checksum.

## Privacy and Security

Veltrix is designed around local, offline system automation.

- Core application monitoring and automation operate locally.
- Application preferences are managed through local storage.
- Supported Windows authentication mechanisms are used for application access protection.
- Hardware-dependent operations are subject to capability validation.
- System controls depend on Windows permissions and supported interfaces.

Refer to [SECURITY.md](SECURITY.md) for security-related information and vulnerability reporting.

## Troubleshooting

| Problem | Suggested Solution |
|---|---|
| Application does not launch | Verify installation, Windows compatibility and required runtime dependencies. |
| Background agent disconnected | Restart Veltrix and verify the background agent status. |
| Settings are not applied | Verify that automation is enabled and the application profile has been saved. |
| Application not discovered | Refresh the application list and verify that the application is installed. |
| Brightness control unavailable | Check whether the display and its driver support brightness control. |
| Energy Saver does not change | Check Windows restrictions, power conditions and supported control availability. |
| Performance mode unavailable | Verify hardware and manufacturer-specific support. |
| Downloaded file appears incomplete | Download again and verify the SHA256 checksum. |
| Git LFS file contains pointer text | Install Git LFS and execute git lfs pull, or use a published release asset. |

## Limitations

Veltrix does not guarantee identical behavior across every Windows device.

Certain operations depend on:

- Windows version and build
- Hardware manufacturer
- Device drivers
- Firmware restrictions
- Operating system permissions
- Available power management interfaces
- Battery and charging conditions

Veltrix is not intended to bypass hardware safety mechanisms, thermal protection or operating system security restrictions.

Actual battery savings and performance improvements vary according to the device, workload and selected preferences.

## Documentation

| Document | Description |
|---|---|
| [Setup Guide](1.1.1/Setup%20Guide.html) | Installation and initial setup |
| [User Guide](1.1.1/User%20Guide.html) | Application usage |
| [Build Instructions](BUILD_INSTRUCTIONS.md) | Development and compilation |
| [Changelog](CHANGELOG.md) | Version history |
| [Contributing](CONTRIBUTING.md) | Contribution guidelines |
| [Code of Conduct](CODE_OF_CONDUCT.md) | Community standards |
| [Security](SECURITY.md) | Security and vulnerability reporting |
| [License](LICENSE) | Software licensing terms |
| [Third-Party Licenses](1.1.1/Licenses/) | Dependency licensing information |

## Contributing

Contributions, bug reports, feature requests and technical improvements are welcome.

1. Fork the repository.
2. Create a feature branch.
3. Implement and test your changes.
4. Commit your changes.
5. Submit a pull request.

Read [CONTRIBUTING.md](CONTRIBUTING.md) before submitting changes.

## Report an Issue

If you encounter a problem or have a feature suggestion, create an issue through the GitHub Issues section.

[Report an Issue](https://github.com/ankitjetxyz-ux/-Veltrix/issues)

When reporting a problem, include your Windows version, device model, Veltrix version and steps to reproduce the issue. Remove personal or sensitive information from any attached logs.

## License

Refer to the [LICENSE](LICENSE) file for the applicable software licensing terms.

Third-party components are distributed according to their respective licenses.

## Developer

Developed and maintained by **Ankit**.

[GitHub Profile](https://github.com/ankitjetxyz-ux)

---

<div align="center">

### Veltrix

**Intelligent automation. Personalized performance. Adaptive computing.**

If you find this project useful, consider giving the repository a star.

</div>
