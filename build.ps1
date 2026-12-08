<#
.SYNOPSIS
    Builds self-contained single-file VOX CLI (transcribe.exe) and GUI (vox-gui.exe)
    executables for win-arm64 and win-x64.
#>
[CmdletBinding()]
param(
    [string[]]$Runtimes = @("win-arm64", "win-x64"),
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$cliProject = Join-Path $root "src\Transcriber\Transcriber.csproj"
$guiProject = Join-Path $root "src\Transcriber.Gui\Transcriber.Gui.csproj"
$distRoot = Join-Path $root "dist"

if (-not $SkipTests) {
    Write-Host "`n==> Running unit tests..." -ForegroundColor Cyan
    dotnet test (Join-Path $root "Transcriber.slnx") --configuration Release --verbosity minimal
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

foreach ($rid in $Runtimes) {
    $outDir = Join-Path $distRoot $rid
    if (Test-Path $outDir) {
        Get-ChildItem $outDir -Force | Remove-Item -Recurse -Force
    } else {
        New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    }

    foreach ($app in @(
        @{ Name = "CLI"; Project = $cliProject; Exe = "transcribe.exe" },
        @{ Name = "GUI"; Project = $guiProject; Exe = "vox-gui.exe" }
    )) {
        Write-Host "`n==> Publishing $($app.Name) ($($app.Exe)) for $rid..." -ForegroundColor Cyan
        dotnet publish $app.Project `
            -c Release `
            -r $rid `
            --self-contained true `
            -p:PublishSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:IncludeAllContentForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true `
            -o $outDir

        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        $exePath = Join-Path $outDir $app.Exe
        $sizeMb = [math]::Round((Get-Item $exePath).Length / 1MB, 1)
        Write-Host "    Built $exePath ($sizeMb MB)" -ForegroundColor Green
    }
}

Write-Host "`nDone! Standalone executables are in $distRoot" -ForegroundColor Green
