[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)]
    [ValidateSet('Stop','Start','Restart','Install','Rebuild')] [string] $Action,
    [string] $InstallPath,
    [string] $SetupPath,
    [string] $ArtifactsPath = $env:VELTRIX_ARTIFACTS_PATH,
    [switch] $Offline
)

$ErrorActionPreference = 'Stop'
if (!$InstallPath) {
    $installed = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Veltrix.Desktop_is1' -ErrorAction SilentlyContinue
    $InstallPath = if ($installed.InstallLocation) { $installed.InstallLocation } else { Join-Path $env:LOCALAPPDATA 'Programs\Veltrix' }
}
$InstallPath = [IO.Path]::GetFullPath($InstallPath).TrimEnd('\')
$ui = Join-Path $InstallPath 'UI\Veltrix.UI.exe'
$agent = Join-Path $InstallPath 'Agent\Veltrix.Service.exe'
$legacyUi = Join-Path $InstallPath 'UI\AdaptiveComputing.UI.exe'
$legacyAgent = Join-Path $InstallPath 'Agent\AdaptiveComputing.Service.exe'
$dashboardNames = @('Veltrix.UI', 'AdaptiveComputing.UI')
$agentNames = @('Veltrix.Service', 'AdaptiveComputing.Service')
$session = [Diagnostics.Process]::GetCurrentProcess().SessionId

function Get-SessionProcesses([string[]] $name) {
    Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session }
}

function Stop-Installed {
    $dashboards = @(Get-SessionProcesses $dashboardNames)
    $agents = @(Get-SessionProcesses $agentNames)
    if (($dashboards | Where-Object Path -notin @($ui, $legacyUi)) -or
        ($agents | Where-Object Path -notin @($agent, $legacyAgent))) {
        throw 'Another Veltrix deployment is running. Stop it from its own tray menu or deployment script.'
    }
    if ($agents.Count -gt 1) { throw 'Multiple agent processes were found. Wait for any status checks to complete and retry.' }
    if ($agents) {
        $runningAgentPath = $agents[0].Path
        & $runningAgentPath agent-stop
        if ($LASTEXITCODE -ne 0) { throw "The installed agent did not stop (exit $LASTEXITCODE)." }
    }
    foreach ($dashboard in $dashboards) {
        if ($dashboard.HasExited) { continue }
        $null = $dashboard.CloseMainWindow()
        if (!$dashboard.WaitForExit(2000)) {
            # Close may send a tray-enabled dashboard to the tray.
            if ($dashboard.Path -notin @($ui, $legacyUi)) { throw 'The dashboard executable could not be verified.' }
            $dashboard.Kill()
            if (!$dashboard.WaitForExit(5000)) { throw 'Windows did not close the installed dashboard.' }
        }
    }
    if ((Get-SessionProcesses $dashboardNames) -or (Get-SessionProcesses $agentNames)) {
        throw 'An Veltrix process is still running.'
    }
}

function Start-Installed {
    if (!(Test-Path -LiteralPath $ui -PathType Leaf) -or !(Test-Path -LiteralPath $agent -PathType Leaf)) {
        throw "The installed dashboard or agent is missing from $InstallPath."
    }
    if (((Get-SessionProcesses $dashboardNames) | Where-Object Path -ne $ui) -or
        ((Get-SessionProcesses $agentNames) | Where-Object Path -ne $agent)) {
        throw 'Stop the other Veltrix deployment before opening this one.'
    }
    Start-Process -FilePath $ui -WorkingDirectory (Split-Path -Parent $ui)
}

function Invoke-BuildStep([string] $Step, [hashtable] $Options = @{}) {
    & "$PSScriptRoot\Adaptive.ps1" $Step -ArtifactsPath $ArtifactsPath @Options
    if ($LASTEXITCODE -ne 0) { throw "The $Step step failed (exit $LASTEXITCODE)." }
}

switch ($Action) {
    'Stop' { Stop-Installed }
    'Start' { Start-Installed }
    'Restart' { Stop-Installed; Start-Installed }
    'Install' {
        if (!$SetupPath) { throw 'Pass the Setup.exe using -SetupPath.' }
        $setup = Get-Item -LiteralPath $SetupPath
        if ($setup.Name -notmatch '^Veltrix-(?<version>\d+\.\d+\.\d+)-x64-Setup\.exe$') { throw 'Select an Veltrix release installer.' }
        $version = $Matches.version
        $expected = Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256
        $manifest = Get-Content -LiteralPath (Join-Path $setup.DirectoryName 'SHA256SUMS.txt')
        if ("$($expected.Hash.ToLowerInvariant())  $($setup.Name)" -notin $manifest) { throw 'The installer SHA-256 does not match its release manifest.' }
        Stop-Installed
        $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', ('/DIR="{0}"' -f $InstallPath))
        $process = Start-Process -FilePath $setup.FullName -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
        if ($process.ExitCode -ne 0) { throw "Setup failed with exit code $($process.ExitCode)." }
        foreach ($binary in $ui, $agent) {
            $assembly = [Reflection.AssemblyName]::GetAssemblyName([IO.Path]::ChangeExtension($binary,'.dll'))
            if ($assembly.Version -ne [version]"$version.0") { throw "Installed version validation failed at $binary." }
        }
        Write-Host "Installed Veltrix $version to $InstallPath."
    }
    'Rebuild' {
        if (!$ArtifactsPath) { throw 'Pass a build directory using -ArtifactsPath.' }
        . "$PSScriptRoot\Deployment.ps1"
        $root = [IO.Path]::GetFullPath($ArtifactsPath)
        $state = Read-DeploymentState $root
        $running = @(Get-SessionProcesses $dashboardNames) + @(Get-SessionProcesses $agentNames)
        if ($running -and $state.Active -and ($running | Where-Object {
            $_.Path -and $_.Path.StartsWith((Join-Path $root "$($state.Active)\"), [StringComparison]::OrdinalIgnoreCase)
        })) {
            Invoke-BuildStep Stop @{ CloseDashboard = $true }
        } else { Stop-Installed }
        $build = @{ SelfContained = $true; Offline = $Offline.IsPresent }
        Invoke-BuildStep Preflight $build
        Invoke-BuildStep Clean @{ Confirm = $false }
        Invoke-BuildStep Recover $build
        Invoke-BuildStep Start
    }
}