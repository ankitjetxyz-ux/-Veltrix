[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory, Position=0)]
    [ValidateSet('Preflight','Build','BuildAgent','Publish','Recover','Start','Stop','Doctor','Rollback','Clean','Test')]
    [string] $Action,
    [string] $ArtifactsPath = $env:VELTRIX_ARTIFACTS_PATH,
    [ValidateSet('Release','Debug')] [string] $Configuration = 'Release',
    [ValidateSet('Unit','Integration','All')] [string] $Suite = 'All',
    [switch] $Offline,
    [switch] $SelfContained,
    [switch] $SafeMode,
    [switch] $CloseDashboard
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Deployment.ps1"
$repo = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
if (!$ArtifactsPath) { $ArtifactsPath = Join-Path $repo 'artifacts' }
$root = [IO.Path]::GetFullPath($ArtifactsPath).TrimEnd('\')
$work = Join-Path $root 'work'
$project = @{
    UI = Join-Path $repo 'src\Veltrix.UI\Veltrix.UI.csproj'
    Agent = Join-Path $repo 'src\Veltrix.Service\Veltrix.Service.csproj'
    Unit = Join-Path $repo 'src\Veltrix.Tests\Veltrix.Tests.csproj'
    Integration = Join-Path $repo 'src\Veltrix.IntegrationTests\Veltrix.IntegrationTests.csproj'
}
$buildOptions = @('-p:UseArtifactsOutput=true', "-p:ArtifactsPath=$work", "-p:Configuration=$Configuration", '-p:CopyRetryCount=0', '-p:UseSharedCompilation=false')
if ($SelfContained) { $buildOptions += @('-p:SelfContained=true', '-p:WindowsAppSDKSelfContained=true') }
$stageName = 'environment'
$operationLock = $null
$savedTemp = $env:TEMP
$savedTmp = $env:TMP
$exitCode = 0

function Invoke-Dotnet([string] $Step, [string[]] $Arguments) {
    Write-Host "[$Step]"
    $logs = Join-Path $root 'logs'
    Assert-PlainPath $logs
    New-Item -Path $logs -ItemType Directory -Force | Out-Null
    $log = Join-Path $logs ($Step.Replace(' ', '-') + '.log')
    Assert-PlainPath $log
    & dotnet @Arguments | Tee-Object -FilePath $log | Write-Host
    if ($LASTEXITCODE -ne 0) { throw "$Step failed with dotnet exit code $LASTEXITCODE." }
}

function Get-WindowsAppRuntime {
    Get-AppxPackage -Name 'Microsoft.WindowsAppRuntime.2' -ErrorAction Stop |
        Where-Object { $_.Architecture -eq 'X64' -and $_.Status -eq 'Ok' -and $_.Version -ge [version]'2.7.2.0' } |
        Sort-Object Version -Descending | Select-Object -First 1
}

function Assert-Runtimes {
    $list = & dotnet --list-runtimes
    if ($LASTEXITCODE -ne 0 -or !($list -match '^Microsoft.WindowsDesktop.App 10\.0\.') -or
        !($list -match '^Microsoft.NETCore.App 10\.0\.')) { throw 'Install the x64 .NET 10 Desktop Runtime.' }
    if (!(Get-WindowsAppRuntime)) { throw 'Install the x64 Windows App Runtime 2.7.2 or later for this Windows user.' }
}

function Check-BuildEnvironment([string[]] $Components, [long] $Required) {
    if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell on Windows.' }
    if ([Environment]::OSVersion.Version.Build -lt 19041) { throw 'Windows build 19041 or later is required.' }
    $localData = [IO.Path]::GetFullPath($env:LOCALAPPDATA)
    $artifactVolume = [IO.Path]::GetPathRoot($root)
    if ($artifactVolume -eq [IO.Path]::GetPathRoot($localData)) {
        Assert-FreeSpace $root ($Required + 256MB) 'Build artifacts and Windows working space'
    } else {
        Assert-FreeSpace $root $Required 'Build artifacts'
        $localVolume = [IO.Path]::GetPathRoot($localData)
        $isolatedNuGet = $env:NUGET_PACKAGES -and $env:NUGET_HTTP_CACHE_PATH -and
            [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($env:NUGET_PACKAGES)) -eq $artifactVolume -and
            [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($env:NUGET_HTTP_CACHE_PATH)) -eq $artifactVolume
        if (!$isolatedNuGet) { Assert-FreeSpace $localVolume 256MB 'Windows and NuGet working space' }
    }
    $sdk = & dotnet --version
    if ($LASTEXITCODE -ne 0 -or "$sdk" -notmatch '^10\.0\.\d+$') { throw 'Install the x64 .NET 10 SDK 10.0.400 or later in the 10.0 series.' }
    foreach ($component in $Components) {
        [xml] $metadata = Get-Content -LiteralPath $project[$component] -Raw
        if ($metadata.Project.PropertyGroup.TargetFramework -notcontains 'net10.0-windows10.0.19041.0') {
            throw "Unexpected target framework in $($project[$component])."
        }
        $base = Split-Path -Parent $project[$component]
        foreach ($reference in $metadata.Project.ItemGroup.ProjectReference.Include) {
            if ($reference -and !(Test-Path -LiteralPath (Join-Path $base $reference) -PathType Leaf)) {
                throw "Missing project reference $reference."
            }
        }
        if ($component -in @('UI','Agent') -and $metadata.Project.PropertyGroup.RuntimeIdentifier -notcontains 'win-x64') {
            throw "Expected win-x64 in $($project[$component])."
        }
        if ($component -eq 'UI' -and @($metadata.Project.ItemGroup.PackageReference.Include) -notcontains 'Microsoft.WindowsAppSDK') {
            throw 'The UI project is missing its Windows App SDK reference.'
        }
    }
    $existing = Get-Process Veltrix.UI,Veltrix.Service -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($work + '\', [StringComparison]::OrdinalIgnoreCase) }
    if ($existing) { throw 'An application process is using the build output. Close it or launch from a verified deployment.' }
    Write-Host "SDK $sdk | artifact volume free $([IO.DriveInfo]::new([IO.Path]::GetPathRoot($root)).AvailableFreeSpace) bytes | reserve $Required bytes"
}

function Restore-Project([string] $Component) {
    $restoreOptions = @()
    if ($Offline) {
        $cache = (& dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $cache -PathType Container)) { throw 'The NuGet global cache is unavailable for offline restore.' }
        $restoreOptions = @('--source', $cache, '-p:NuGetAudit=false')
    }
    Invoke-Dotnet "restore $Component" (@('restore', $project[$Component]) + $buildOptions + $restoreOptions)
}

function Build-Project([string] $Component) {
    Restore-Project $Component
    Invoke-Dotnet "build $Component" (@('build', $project[$Component], '--no-restore', '--nologo', '-m:1') + $buildOptions)
}

function Invoke-Agent([string] $Directory, [string] $Command, [switch] $Capture) {
    $exe = Join-Path $Directory 'Agent\Veltrix.Service.exe'
    $result = & $exe $Command
    $code = $LASTEXITCODE
    if ($Capture) { return @{ Code = $code; Output = ($result -join [Environment]::NewLine) } }
    $result | Write-Host
    if ($code -ne 0) { throw "Agent command $Command failed with exit code $code." }
}

function Publish-Deployment {
    $stage = Join-Path $root 'stage'
    Remove-GeneratedDirectory $root 'stage'
    foreach ($component in 'Agent','UI') {
        Build-Project $component
        Invoke-Dotnet "publish $component" (@('publish', $project[$component], '--no-build', '--no-restore',
            '--self-contained', $SelfContained.IsPresent.ToString().ToLowerInvariant(), '-o', (Join-Path $stage $component)) + $buildOptions)
    }
    Assert-DeploymentFiles $stage
    $protocol = Invoke-Agent $stage 'deployment-info' -Capture
    if ($protocol.Code -ne 0) { throw "Agent runtime metadata could not be verified. $($protocol.Output)" }
    $info = $protocol.Output | ConvertFrom-Json
    if (!$info.Protocol -or $info.ConfigurationSchema -ne 1) { throw 'The staged agent reported incompatible deployment metadata.' }
    $manifest = @{ Schema = 1; ConfigurationSchema = $info.ConfigurationSchema; Protocol = $info.Protocol
        CreatedUtc = [DateTimeOffset]::UtcNow.ToString('O'); Files = @(Get-DeploymentInventory $stage) }
    $manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $stage 'ready.json') -Encoding UTF8
    $null = Assert-Deployment $stage
    $current = Read-DeploymentState $root
    $slot = @('slot-a', 'slot-b', 'slot-c') | Where-Object { $_ -notin @($current.Active, $current.Previous) } | Select-Object -First 1
    $destination = Join-Path $root $slot
    $running = Get-Process Veltrix.UI,Veltrix.Service -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($destination + '\', [StringComparison]::OrdinalIgnoreCase) }
    if ($running) { throw 'The available deployment slot is still in use. Stop the running deployment before publishing again.' }
    Remove-GeneratedDirectory $root $slot
    [IO.Directory]::Move($stage, $destination)
    Write-DeploymentState $root $slot $current.Active
    Write-Host "Validated deployment $destination"
    Write-Host "Deployment bytes $(($manifest.Files | Measure-Object -Property Length -Sum).Sum)"
}

function Start-Deployment([string] $Directory) {
    $manifest = Assert-Deployment $Directory
    if (!(Test-Path -LiteralPath (Join-Path $Directory 'UI\coreclr.dll'))) { Assert-Runtimes }
    $exe = Join-Path $Directory 'Agent\Veltrix.Service.exe'
    $ui = Join-Path $Directory 'UI\Veltrix.UI.exe'
    $uiProcesses = Get-Process Veltrix.UI,AdaptiveComputing.UI -ErrorAction SilentlyContinue |
        Where-Object { $_.SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId }
    if ($uiProcesses | Where-Object { !$_.Path -or $_.Path -ne $ui }) {
        throw 'Exit the older dashboard from its tray menu before starting this deployment.'
    }
    $probe = Invoke-Agent $Directory 'agent-status' -Capture
    if ($probe.Code -in @(0, 3)) {
        $activeAgent = $probe.Output | ConvertFrom-Json
        if ($activeAgent.Protocol -ne $manifest.Protocol -or $activeAgent.Executable -ne $exe -or
            [bool]$activeAgent.SafeMode -ne [bool]$SafeMode) {
            throw 'A different or older agent is running. Use Stop before starting this deployment.'
        }
    } elseif ($probe.Code -eq 4) {
        $mode = if ($SafeMode) { @('--safe-mode', 'true') } else { @('--background', 'true') }
        $process = Start-Process -FilePath $exe -ArgumentList $mode -WorkingDirectory (Split-Path -Parent $exe) -WindowStyle Hidden -PassThru
        $ready = $false
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds(25)
        do {
            if ($process.HasExited) { throw "The agent exited with code $($process.ExitCode). Run Doctor for its startup error." }
            Start-Sleep -Milliseconds 300
            $probe = Invoke-Agent $Directory 'agent-status' -Capture
            if ($probe.Code -eq 0) {
                $activeAgent = $probe.Output | ConvertFrom-Json
                $ready = $activeAgent.ProcessId -eq $process.Id -and $activeAgent.Protocol -eq $manifest.Protocol -and
                    $activeAgent.Executable -eq $exe -and [bool]$activeAgent.SafeMode -eq [bool]$SafeMode
                if (!$ready) { throw 'A different agent answered the startup request.' }
            } elseif ($probe.Code -ne 4) { throw "Agent handshake failed. $($probe.Output)" }
        } until ($ready -or [DateTimeOffset]::UtcNow -ge $deadline)
        if (!$ready) { throw 'The agent did not complete the startup handshake. Run Doctor.' }
    } else { throw "Agent handshake failed. $($probe.Output)" }
    if (!$SafeMode) { Invoke-Agent $Directory 'update-startup-path' }
    $dashboard = Start-Process -FilePath $ui -WorkingDirectory (Split-Path -Parent $ui) -ArgumentList '--managed-agent' -PassThru
    if ($uiProcesses) {
        Write-Host 'Agent handshake verified. Existing dashboard activation requested.'
    } elseif ($dashboard.WaitForExit(5000)) {
        throw "The dashboard exited during startup with code $($dashboard.ExitCode). Check the Windows Application log."
    } else {
        Write-Host 'Agent handshake verified. Dashboard is running.'
    }
}

Push-Location -LiteralPath $repo
try {
    $compiles = $Action -in @('Preflight','Build','BuildAgent','Publish','Recover','Test')
    if ($compiles) {
        $components = switch ($Action) {
            'BuildAgent' { @('Agent') }
            'Test' { if ($Suite -eq 'All') { @('Unit','Integration') } else { @($Suite) } }
            default { @('Agent','UI') }
        }
        $reserve = switch ($Action) {
            { $_ -in @('Publish','Recover') } { 1536MB }
            'BuildAgent' { 512MB }
            'Test' { 768MB }
            default { 1024MB }
        }
        Check-BuildEnvironment $components $reserve
    }
    Initialize-ArtifactRoot $root $repo
    $guard = Join-Path $root 'operation.lock'
    Assert-PlainPath $guard
    $operationLock = [IO.File]::Open($guard, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    if ($compiles) {
        $scratch = Join-Path $root 'scratch'
        Assert-PlainPath $scratch
        New-Item -Path $scratch -ItemType Directory -Force | Out-Null
        $env:TEMP = $scratch
        $env:TMP = $scratch
        Assert-PlainPath $work
    }
    $stageName = $Action
    switch ($Action) {
        'Preflight' { foreach ($component in $components) { Restore-Project $component }; Write-Host 'Build preflight passed.' }
        { $_ -in @('Build','BuildAgent') } { foreach ($component in $components) { Build-Project $component } }
        { $_ -in @('Publish','Recover') } { Publish-Deployment }
        'Test' {
            foreach ($component in $components) {
                Restore-Project $component
                Invoke-Dotnet $component (@('test', $project[$component], '--no-restore', '--nologo',
                    '--results-directory', (Join-Path $root 'test-results'), '--logger', "trx;LogFileName=$component.trx") + $buildOptions)
            }
        }
        'Clean' {
            $locked = Get-Process Veltrix.UI,Veltrix.Service -ErrorAction SilentlyContinue |
                Where-Object { $_.Path -and $_.Path.StartsWith($work + '\', [StringComparison]::OrdinalIgnoreCase) }
            if ($locked) { throw 'Close the Veltrix processes using the generated build output before cleaning it.' }
            foreach ($name in 'work','stage','scratch','test-results','logs') {
                if ($PSCmdlet.ShouldProcess((Join-Path $root $name), 'Remove generated files')) { Remove-GeneratedDirectory $root $name }
            }
        }
        'Rollback' {
            $state = Read-DeploymentState $root
            if (!$state.Previous) { throw 'A previous validated deployment is unavailable.' }
            $null = Assert-Deployment (Join-Path $root $state.Previous)
            Write-DeploymentState $root $state.Previous $state.Active
            Write-Host "Selected rollback deployment $($state.Previous)."
        }
        'Start' {
            $state = Read-DeploymentState $root
            if (!$state.Active) { throw 'No validated deployment exists. Run Recover first.' }
            Start-Deployment (Join-Path $root $state.Active)
        }
        'Stop' {
            $state = Read-DeploymentState $root
            if (!$state.Active) { throw 'No validated deployment exists for the shutdown client.' }
            $directory = Join-Path $root $state.Active
            $null = Assert-Deployment $directory
            Invoke-Agent $directory 'agent-stop'
            if ($CloseDashboard) {
                $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
                $allowed = @($state.Active, $state.Previous) | Where-Object { $_ } |
                    ForEach-Object { Join-Path $root "$_\UI\Veltrix.UI.exe" }
                foreach ($dashboard in (Get-Process Veltrix.UI -ErrorAction SilentlyContinue)) {
                    if ($dashboard.SessionId -ne $session) { continue }
                    if (!$dashboard.Path -or $dashboard.Path -notin $allowed) {
                        throw 'A dashboard outside the managed deployment is open. Exit it from its tray menu.'
                    }
                    if ($dashboard.HasExited) { continue }
                    $null = $dashboard.CloseMainWindow()
                    if (!$dashboard.WaitForExit(1500)) {
                        $dashboard.Kill()
                        if (!$dashboard.WaitForExit(5000)) { throw 'Windows did not close the managed dashboard.' }
                    }
                    Write-Host "Dashboard stopped (PID $($dashboard.Id))."
                }
            } else {
                Write-Host 'Use Exit in the dashboard tray menu to close an open dashboard.'
            }
        }
        'Doctor' {
            [IO.DriveInfo]::GetDrives() | Where-Object { $_.IsReady -and $_.DriveType -eq 'Fixed' } |
                ForEach-Object { Write-Host "$($_.Name) free $($_.AvailableFreeSpace) bytes" }
            Write-Host "Windows session $([Diagnostics.Process]::GetCurrentProcess().SessionId)"
            $state = Read-DeploymentState $root
            & dotnet --list-runtimes
            $appRuntime = Get-WindowsAppRuntime
            if ($appRuntime) { Write-Host "Windows App Runtime x64 $($appRuntime.Version)" }
            else { Write-Host 'Shared Windows App Runtime 2.7.2 or later is unavailable.' }
            $data = Join-Path $env:LOCALAPPDATA 'Veltrix'
            $legacyData = Join-Path $env:LOCALAPPDATA 'AdaptiveComputing'
            if (!(Test-Path -LiteralPath $data) -and (Test-Path -LiteralPath $legacyData)) { $data = $legacyData }
            Write-Host "State database exists $([IO.File]::Exists((Join-Path $data 'state.db')))"
            foreach ($log in 'agent-startup-error.log','ui-startup-error.log','agent-diagnostics.log') {
                $logPath = Join-Path $data $log
                if (Test-Path -LiteralPath $logPath -PathType Leaf) {
                    $last = Get-Content -LiteralPath $logPath -Tail 100 | Where-Object { $_ -match '^\d{4}-\d{2}-\d{2}T' } | Select-Object -Last 1
                    Write-Host "$log $last"
                }
            }
            if (!$state.Active) { throw 'No validated deployment exists. Run Recover.' }
            $directory = Join-Path $root $state.Active
            $validated = Assert-Deployment $directory
            Write-Host "Deployment $directory verified. Expected protocol $($validated.Protocol)."
            if (!$appRuntime -and !(Test-Path -LiteralPath (Join-Path $directory 'UI\coreclr.dll'))) {
                throw 'Windows App Runtime 2.7.2 or later is not registered for this user.'
            }
            Invoke-Agent $directory 'agent-status'
            Invoke-Agent $directory 'agent-report'
        }
    }
} catch {
    [Console]::Error.WriteLine("[$stageName] $($_.Exception.Message)")
    $exitCode = switch ($stageName) {
        'environment' { 10 }
        { $_ -in @('Preflight','Build','BuildAgent','Test') } { 11 }
        { $_ -in @('Publish','Recover','Rollback','Clean') } { 12 }
        { $_ -in @('Start','Stop') } { 13 }
        'Doctor' { 14 }
        default { 1 }
    }
} finally {
    if ($operationLock) { $operationLock.Dispose() }
    $env:TEMP = $savedTemp
    $env:TMP = $savedTmp
    Pop-Location
}
exit $exitCode
