function Assert-PlainPath([string] $Path) {
    for ($part = [IO.Path]::GetFullPath($Path); $part; $part = Split-Path -Parent $part) {
        if ((Test-Path -LiteralPath $part) -and
            ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "A junction or symbolic link is not supported at $part."
        }
    }
}

function Assert-FreeSpace([string] $Path, [long] $Required, [string] $Purpose) {
    $volume = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Path))
    if ($volume.DriveType -ne [IO.DriveType]::Fixed -or !$volume.IsReady) {
        throw "$Purpose requires a local fixed drive. Use -ArtifactsPath on an available local drive."
    }
    $available = $volume.AvailableFreeSpace
    if ($available -lt $Required) {
        $missing = $Required - $available
        throw "$Purpose on $($volume.Name) needs $missing more bytes ($([math]::Ceiling($missing / 1MB)) MiB). Required $Required bytes, available $available bytes."
    }
}

function Initialize-ArtifactRoot([string] $Root, [string] $Repository) {
    Assert-PlainPath $Root
    if ($Root.TrimEnd('\') -eq [IO.Path]::GetPathRoot($Root).TrimEnd('\') -or
        $Root -eq $Repository -or $Repository.StartsWith($Root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Choose a dedicated artifact directory outside the source tree or a subdirectory named artifacts.'
    }
    $marker = Join-Path $Root '.veltrix-artifacts'
    if (!(Test-Path -LiteralPath $marker -PathType Leaf)) {
        if ((Test-Path -LiteralPath $Root) -and @(Get-ChildItem -LiteralPath $Root -Force).Count) {
            throw "The artifact directory is not empty or owned by this project. Choose another directory: $Root"
        }
        New-Item -ItemType Directory -Path $Root -Force | Out-Null
        [IO.File]::WriteAllText($marker, $Repository)
    }
    Assert-PlainPath $marker
    if ([IO.File]::ReadAllText($marker) -ne $Repository) {
        throw "The artifact directory belongs to another checkout: $Root"
    }
}

function Remove-GeneratedDirectory([string] $Parent, [string] $Child) {
    if ($Child -notin @('work', 'stage', 'slot-a', 'slot-b', 'slot-c', 'logs', 'test-results', 'scratch')) {
        throw 'The requested cleanup directory is outside the generated layout.'
    }
    $target = [IO.Path]::GetFullPath((Join-Path $Parent $Child))
    if ((Split-Path -Parent $target) -ne $Parent -or !(Test-Path -LiteralPath $target)) { return }
    Assert-PlainPath $target
    if (@(Get-ChildItem -LiteralPath $target -Force -Recurse -Attributes ReparsePoint).Count) {
        throw "Cleanup blocked by a junction or symbolic link within $target."
    }
    Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction Stop
}

function Read-DeploymentState([string] $Root) {
    $path = Join-Path $Root 'deployment.json'
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { return @{ Active = $null; Previous = $null } }
    Assert-PlainPath $path
    $state = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($state.Schema -ne 1 -or $state.Active -notin @('slot-a', 'slot-b', 'slot-c') -or
        ($state.Previous -and ($state.Previous -eq $state.Active -or $state.Previous -notin @('slot-a', 'slot-b', 'slot-c')))) {
        throw "Invalid deployment state file $path."
    }
    return $state
}

function Write-DeploymentState([string] $Root, [string] $Active, [string] $Previous) {
    $path = Join-Path $Root 'deployment.json'
    $next = Join-Path $Root 'deployment.next.json'
    Assert-PlainPath $next
    $json = @{ Schema = 1; Active = $Active; Previous = $Previous } | ConvertTo-Json -Compress
    [IO.File]::WriteAllText($next, $json)
    if (Test-Path -LiteralPath $path) {
        [IO.File]::Replace($next, $path, [NullString]::Value)
    } else {
        [IO.File]::Move($next, $path)
    }
}

function Assert-X64Executable([string] $Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D -or $reader.BaseStream.Length -lt 64) { throw "Invalid executable $Path." }
        $reader.BaseStream.Position = 60
        $reader.BaseStream.Position = $reader.ReadInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw "Expected x64 executable $Path." }
    } finally { $reader.Dispose() }
}

function Get-DeploymentInventory([string] $Directory) {
    Assert-PlainPath $Directory
    foreach ($component in 'UI', 'Agent') {
        $base = Join-Path $Directory $component
        Assert-PlainPath $base
        foreach ($file in Get-ChildItem -LiteralPath $base -File -Recurse -Force) {
            Assert-PlainPath $file.FullName
            [pscustomobject]@{
                Path = $file.FullName.Substring($Directory.Length + 1)
                Length = $file.Length
                Sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            }
        }
    }
}

function Assert-DeploymentFiles([string] $Directory) {
    foreach ($relative in @(
        'UI\Veltrix.UI.exe', 'UI\Veltrix.UI.dll', 'UI\Veltrix.UI.deps.json',
        'UI\Veltrix.UI.runtimeconfig.json', 'UI\Veltrix.Core.dll',
        'UI\Microsoft.WinUI.dll', 'UI\App.xbf', 'UI\Views\MainWindow.xbf',
        'UI\Views\DashboardPage.xbf', 'UI\Assets\Veltrix.ico',
        'Agent\Veltrix.Service.exe', 'Agent\Veltrix.Service.dll', 'Agent\Veltrix.Service.deps.json',
        'Agent\Veltrix.Service.runtimeconfig.json', 'Agent\Veltrix.Core.dll', 'Agent\e_sqlite3.dll'
    )) {
        $file = Get-Item -LiteralPath (Join-Path $Directory $relative) -ErrorAction SilentlyContinue
        if (!$file -or $file.PSIsContainer -or !$file.Length) { throw "Missing or empty deployment file $relative." }
        Assert-PlainPath $file.FullName
    }
    if (!(Test-Path -LiteralPath (Join-Path $Directory 'UI\Veltrix.UI.pri') -PathType Leaf) -and
        !(Test-Path -LiteralPath (Join-Path $Directory 'UI\resources.pri') -PathType Leaf)) {
        throw 'The dashboard has no compiled resource index.'
    }
    Assert-X64Executable (Join-Path $Directory 'UI\Veltrix.UI.exe')
    Assert-X64Executable (Join-Path $Directory 'Agent\Veltrix.Service.exe')
    $selfContained = Test-Path -LiteralPath (Join-Path $Directory 'UI\coreclr.dll')
    if ($selfContained) {
        foreach ($relative in 'UI\hostfxr.dll', 'UI\Microsoft.WindowsAppRuntime.dll', 'Agent\coreclr.dll', 'Agent\hostfxr.dll') {
            Assert-X64Executable (Join-Path $Directory $relative)
        }
    } else {
        Assert-X64Executable (Join-Path $Directory 'UI\Microsoft.WindowsAppRuntime.Bootstrap.dll')
    }
    foreach ($relative in 'UI\Veltrix.UI', 'Agent\Veltrix.Service') {
        $runtime = Get-Content -LiteralPath (Join-Path $Directory "$relative.runtimeconfig.json") -Raw | ConvertFrom-Json
        $dependencies = Get-Content -LiteralPath (Join-Path $Directory "$relative.deps.json") -Raw | ConvertFrom-Json
        if ($runtime.runtimeOptions.tfm -notin @('net8.0', 'net10.0') -or $dependencies.runtimeTarget.name -notmatch '/win-x64$') {
            throw "Unexpected runtime metadata for $relative."
        }
    }
    if ((Get-FileHash -LiteralPath (Join-Path $Directory 'UI\Veltrix.Core.dll')).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $Directory 'Agent\Veltrix.Core.dll')).Hash) {
        throw 'The dashboard and agent have different Core assemblies. Rebuild both from the same checkout.'
    }
}

function Assert-Deployment([string] $Directory) {
    Assert-DeploymentFiles $Directory
    $seal = Join-Path $Directory 'ready.json'
    Assert-PlainPath $seal
    $manifest = Get-Content -LiteralPath $seal -Raw | ConvertFrom-Json
    if ($manifest.Schema -ne 1 -or $manifest.ConfigurationSchema -ne 1 -or !$manifest.Protocol) {
        throw 'The deployment has no compatible readiness manifest.'
    }
    $actual = @(Get-DeploymentInventory $Directory)
    $diff = Compare-Object -ReferenceObject @($manifest.Files) -DifferenceObject $actual -Property Path,Length,Sha256
    if ($diff) { throw "Deployment integrity check failed for $($diff[0].Path). Publish again or roll back." }
    return $manifest
}
