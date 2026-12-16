[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ArtifactsPath,
    [Parameter(Mandatory)] [string] $Compiler,
    [Parameter(Mandatory)] [string] $OutputPath
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Deployment.ps1"
$repo = Split-Path -Parent $PSScriptRoot
[xml] $buildMetadata = Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw
$version = @($buildMetadata.Project.PropertyGroup.Version | Where-Object { $_ }) -join ''
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'The release version must have three numeric components.' }
$root = (Get-Item -LiteralPath $ArtifactsPath).FullName
$output = [IO.Path]::GetFullPath($OutputPath)
Assert-PlainPath $output
$state = Read-DeploymentState $root
if (!$state.Active) { throw 'Build a self-contained Release deployment with veltrix.ps1 Recover -SelfContained first.' }
$payload = Join-Path $root $state.Active
$null = Assert-Deployment $payload
foreach ($component in 'UI', 'Agent') {
    $exe = Get-Item -LiteralPath (Join-Path $payload "$component\Veltrix.$(if ($component -eq 'UI') { 'UI' } else { 'Service' }).exe")
    $assembly = [Reflection.AssemblyName]::GetAssemblyName([IO.Path]::ChangeExtension($exe.FullName, '.dll'))
    if ($assembly.Version -ne [version]"$version.0" -or !(Test-Path -LiteralPath (Join-Path $exe.DirectoryName 'coreclr.dll'))) {
        throw "Expected the self-contained Version $version binary for $component."
    }
}
$setupName = "Veltrix-$version-x64-Setup.exe"
$zipName = "Veltrix-$version-Windows-x64.zip"
if (Test-Path -LiteralPath (Join-Path $output $zipName)) { throw 'Choose a new release output folder.' }
New-Item -Path $output -ItemType Directory -Force | Out-Null
$notices = Join-Path $output 'Licenses'
Assert-PlainPath $notices
New-Item -Path $notices -ItemType Directory -Force | Out-Null
$dependencies = @{}
foreach ($name in 'Veltrix.UI', 'Veltrix.Service') {
    $assets = Join-Path $root "work\obj\$name\project.assets.json"
    $graph = Get-Content -LiteralPath $assets -Raw | ConvertFrom-Json
    foreach ($package in $graph.libraries.PSObject.Properties) {
        if ($package.Value.type -ne 'package' -or $dependencies.ContainsKey($package.Name)) { continue }
        $dependencies[$package.Name] = "https://www.nuget.org/packages/$($package.Name)"
        $folder = Join-Path $graph.project.restore.packagesPath $package.Value.path
        if (!(Test-Path -LiteralPath $folder -PathType Container)) { throw "Package notices unavailable at $folder." }
        $sourceNotices = @(Get-ChildItem -LiteralPath $folder -File | Where-Object Name -match 'license|notice|copying')
        if ($sourceNotices) {
            $target = Join-Path $notices ($package.Name.Replace('/', '-'))
            New-Item -Path $target -ItemType Directory -Force | Out-Null
            $sourceNotices | Copy-Item -Destination $target
        }
    }
}
$dependencies.Values | Sort-Object | Set-Content -LiteralPath (Join-Path $notices 'Package sources.txt') -Encoding UTF8
& $Compiler "/DVersion=$version" "/DPayloadDir=$payload" "/DNoticesDir=$notices" "/O$output" (Join-Path $repo 'installer\Veltrix.iss')
if ($LASTEXITCODE -ne 0) { throw "Setup compilation failed with exit code $LASTEXITCODE." }

$files = @($setupName, 'Setup Guide.html', 'User Guide.html', 'LICENSE')
foreach ($guide in $files[1..2]) { Copy-Item -LiteralPath (Join-Path $repo "docs\release\$guide") -Destination $output }
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $output
$zip = Join-Path $output $zipName
Compress-Archive -LiteralPath ($files | ForEach-Object { Join-Path $output $_ }) -DestinationPath $zip -CompressionLevel Fastest
$hashes = foreach ($name in $setupName, $zipName) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $output $name) -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $name"
}
$hashes | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ASCII
Write-Host "Release package $zip"
