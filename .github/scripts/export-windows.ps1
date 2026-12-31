param(
	[Parameter(Mandatory = $true)][string]$GodotVersion,
	[Parameter(Mandatory = $true)][string]$TemplateVersion,
	[Parameter(Mandatory = $true)][string]$ProjectDirectory,
	[Parameter(Mandatory = $true)][string]$ProjectFile,
	[Parameter(Mandatory = $true)][string]$ExportDirectory,
	[Parameter(Mandatory = $true)][string]$ExportPreset,
	[Parameter(Mandatory = $true)][string]$ExportFile,
	[string]$BuildTarget = ""
)

$ErrorActionPreference = "Stop"

if ($BuildTarget) {
	$env:BV_BUILD_TARGET = $BuildTarget
}

$godotArchive = Join-Path $env:RUNNER_TEMP "godot.zip"
$godotDirectory = Join-Path $env:RUNNER_TEMP "godot"
$templateArchive = Join-Path $env:RUNNER_TEMP "templates.tpz"
$templateExtract = Join-Path $env:RUNNER_TEMP "godot-templates"
$templateDirectory = Join-Path $env:APPDATA "Godot\export_templates\$TemplateVersion"

$godot = Get-ChildItem -Path $godotDirectory -Recurse -File -Filter "Godot_*_mono_win64_console.exe" -ErrorAction SilentlyContinue |
	Select-Object -First 1
if (-not $godot) {
	curl.exe --fail --location --retry 3 --output $godotArchive `
		"https://github.com/godotengine/godot/releases/download/$GodotVersion/Godot_v${GodotVersion}_mono_win64.zip"
	if ($LASTEXITCODE -ne 0) { throw "Godot download failed with exit code $LASTEXITCODE." }
	New-Item -ItemType Directory -Path $godotDirectory -Force | Out-Null
	tar.exe -xf $godotArchive -C $godotDirectory
	if ($LASTEXITCODE -ne 0) { throw "Godot extraction failed with exit code $LASTEXITCODE." }
	$godot = Get-ChildItem -Path $godotDirectory -Recurse -File -Filter "Godot_*_mono_win64_console.exe" |
		Select-Object -First 1
}

if (-not $godot) {
	throw "Could not locate the Godot .NET console executable."
}

$releaseTemplate = Join-Path $templateDirectory "windows_release_x86_64.exe"
if (-not (Test-Path -LiteralPath $releaseTemplate -PathType Leaf)) {
	curl.exe --fail --location --retry 3 --output $templateArchive `
		"https://github.com/godotengine/godot/releases/download/$GodotVersion/Godot_v${GodotVersion}_mono_export_templates.tpz"
	if ($LASTEXITCODE -ne 0) { throw "Godot template download failed with exit code $LASTEXITCODE." }
	New-Item -ItemType Directory -Path $templateExtract -Force | Out-Null
	tar.exe -xf $templateArchive -C $templateExtract
	if ($LASTEXITCODE -ne 0) { throw "Godot template extraction failed with exit code $LASTEXITCODE." }
	New-Item -ItemType Directory -Path $templateDirectory -Force | Out-Null
	Copy-Item -Path (Join-Path $templateExtract "templates\*") -Destination $templateDirectory -Recurse -Force
}

dotnet restore $ProjectFile --nologo
if ($LASTEXITCODE -ne 0) {
	throw "dotnet restore failed with exit code $LASTEXITCODE."
}

# Headless Godot initializes the editor before it switches to the export
# configuration. On a fresh runner it therefore needs the Debug assembly for
# C# autoload discovery even though the shipped binary is ExportRelease.
dotnet build $ProjectFile --configuration Debug --no-restore --nologo
if ($LASTEXITCODE -ne 0) {
	throw "dotnet Debug prebuild failed with exit code $LASTEXITCODE."
}

dotnet build $ProjectFile --configuration ExportRelease --no-restore --nologo
if ($LASTEXITCODE -ne 0) {
	throw "dotnet build failed with exit code $LASTEXITCODE."
}

New-Item -ItemType Directory -Path $ExportDirectory -Force | Out-Null

$exportPath = Join-Path $ExportDirectory $ExportFile

# The Windows console wrapper can wait for the Roslyn compiler server spawned
# by Godot's export-time .NET build. Compile in-process to avoid that child.
$env:UseSharedCompilation = "false"

& $godot.FullName --headless --path $ProjectDirectory --export-release $ExportPreset $exportPath
if ($LASTEXITCODE -ne 0) {
	throw "Godot export failed with exit code $LASTEXITCODE."
}

$packPath = [System.IO.Path]::ChangeExtension($exportPath, ".pck")
$requiredNativeLibraries = @(
	"Luau.VM.dll",
	"Luau.Compiler.dll",
	"discord_game_sdk.dll"
)
$missingNativeLibraries = @($requiredNativeLibraries | Where-Object {
	-not (Get-ChildItem -LiteralPath $ExportDirectory -Recurse -File -Filter $_ -ErrorAction SilentlyContinue)
})
if (
	-not (Test-Path -LiteralPath $exportPath -PathType Leaf) -or
	-not (Test-Path -LiteralPath $packPath -PathType Leaf) -or
	(Get-Item -LiteralPath $packPath).Length -eq 0 -or
	$missingNativeLibraries.Count -gt 0
) {
	Get-ChildItem -Path $ExportDirectory -Recurse | ForEach-Object { Write-Host $_.FullName }
	throw "Windows export is incomplete; expected a non-empty executable, PCK, and the required native payload: $($requiredNativeLibraries -join ', ')."
}

Write-Host "Windows export completed: $exportPath"
Write-Host "Export size: $([Math]::Round((Get-ChildItem -Path $ExportDirectory -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 2)) MB"
