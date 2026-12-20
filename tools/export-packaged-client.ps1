param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("windows", "macos", "linux")]
    [string]$Platform,

    [Parameter(Mandatory = $true)]
    [string]$Package,

    [Parameter(Mandatory = $true)]
    [string]$OutputDirectory,

    [string]$Godot = "godot"
)

$ErrorActionPreference = "Stop"
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$projectDirectory = Join-Path $repositoryRoot "BrickVerse"
$packagePath = (Resolve-Path -LiteralPath $Package).Path
$outputRoot = [System.IO.Path]::GetFullPath($OutputDirectory)

New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null

$preset = switch ($Platform) {
    "windows" { "Client Windows" }
    "macos" { "Client macOS" }
    "linux" { "Client Linux" }
}
$exportPath = switch ($Platform) {
    "windows" { Join-Path $outputRoot "BrickVerseExperience.exe" }
    "macos" { Join-Path $outputRoot "BrickVerseExperience.app" }
    "linux" { Join-Path $outputRoot "BrickVerseExperience.x86_64" }
}

dotnet build (Join-Path $projectDirectory "BrickVerse.csproj") --configuration ExportRelease --nologo
if ($LASTEXITCODE -ne 0) { throw "The ExportRelease build failed." }

& $Godot --headless --path $projectDirectory --export-release $preset $exportPath
if ($LASTEXITCODE -ne 0) { throw "Godot failed to export the $Platform client." }

$packageDestination = if ($Platform -eq "macos") {
    Join-Path $exportPath "Contents\MacOS\experience.bvxlo"
} else {
    Join-Path $outputRoot "experience.bvxlo"
}
Copy-Item -LiteralPath $packagePath -Destination $packageDestination -Force

Write-Host "Packaged $Platform client: $exportPath"
Write-Host "Embedded experience: $packageDestination"
