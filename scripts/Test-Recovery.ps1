[CmdletBinding()]
param([string] $ScratchPath = $env:TEMP)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Deployment.ps1"
$workspace = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$scratch = [IO.Path]::GetFullPath($ScratchPath)
Assert-PlainPath $scratch
$testRoot = Join-Path $scratch ("adaptive-recovery-test-" + [guid]::NewGuid().ToString('N'))

function Assert-Fails([scriptblock] $Operation, [string] $Message) {
    try { & $Operation } catch {
        if ($_.Exception.Message -like $Message) { return }
        throw
    }
    throw "Expected failure matching $Message."
}

try {
    $volume = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($testRoot))
    Assert-Fails { Assert-FreeSpace $testRoot ($volume.TotalSize + 1) 'Regression' } '*needs * more bytes*'

    Initialize-ArtifactRoot $testRoot $workspace
    Write-DeploymentState $testRoot 'slot-a' 'slot-b'
    $pointer = Join-Path $testRoot 'deployment.json'
    $first = Get-Content -LiteralPath $pointer -Raw
    $slot = Join-Path $testRoot 'slot-c'
    New-Item -Path $slot -ItemType Directory | Out-Null
    Assert-Fails { Assert-DeploymentFiles $slot } '*Veltrix.UI.exe*'
    if ((Get-Content -LiteralPath $pointer -Raw) -ne $first) { throw 'Invalid deployment changed the active slot.' }

    function dotnet {
        if ($args[0] -eq '--version') {
            $global:LASTEXITCODE = 0
            '8.0.428'
        } elseif ($args[0] -eq 'restore') {
            $global:LASTEXITCODE = 0
        } elseif ($args[0] -eq 'build') {
            $global:LASTEXITCODE = 98
            'Simulated build failure'
        } else {
            throw "The recovery workflow advanced to $($args[0]) after a failed build."
        }
    }
    & "$PSScriptRoot\veltrix.ps1" Recover -ArtifactsPath $testRoot
    if ($LASTEXITCODE -ne 12) { throw "Build failure returned $LASTEXITCODE instead of deployment failure code 12." }
    if ((Get-Content -LiteralPath $pointer -Raw) -ne $first) { throw 'Failed build changed the active deployment.' }
    if (Test-Path -LiteralPath (Join-Path $testRoot 'stage')) { throw 'The failed build created a deployment.' }

    Write-DeploymentState $testRoot 'slot-b' 'slot-a'
    $state = Read-DeploymentState $testRoot
    if ($state.Active -ne 'slot-b' -or $state.Previous -ne 'slot-a') { throw 'Deployment pointer could not switch to the previous slot.' }
    Write-Host 'Recovery regressions passed. No agent or dashboard was started.'
} finally {
    if ((Split-Path -Parent $testRoot) -eq $scratch -and (Test-Path -LiteralPath $testRoot)) {
        Assert-PlainPath $testRoot
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
