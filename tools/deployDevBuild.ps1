<#
.SYNOPSIS
    Builds a local Desuwa host binary and configures DESUWA_DEV_BUILD_DIR for external plugin debugging.
.DESCRIPTION
    Compiles Desuwa/Desuwa.csproj into a standalone dev-build folder (default: %LOCALAPPDATA%\Desuwa\dev-build)
    and sets the User-level DESUWA_DEV_BUILD_DIR environment variable used by Desuwa plugin launchSettings.json.
    Optionally packs Desuwa.Framework and Desuwa.Templates into a local NuGet feed and installs the template.
.EXAMPLE
    .\tools\deployDevBuild.ps1
.EXAMPLE
    .\tools\deployDevBuild.ps1 -PackLocalFeed
.EXAMPLE
    .\tools\deployDevBuild.ps1 -Configuration Release -OutputDir D:\DesuwaDev
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",

    [string]$OutputDir = (Join-Path $env:LOCALAPPDATA "Desuwa\dev-build"),

    [switch]$PackLocalFeed,

    [string]$LocalFeedDir = (Join-Path $env:LOCALAPPDATA "Desuwa\local-nuget"),

    [switch]$NoEnv
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$hostProject = Join-Path $repoRoot "Desuwa\Desuwa.csproj"
$frameworkProject = Join-Path $repoRoot "Desuwa.Framework\Desuwa.Framework.csproj"
$templatesProject = Join-Path $repoRoot "templates\Desuwa.Templates\Desuwa.Templates.csproj"

if (-not (Test-Path $hostProject)) {
    throw "Could not find Desuwa host project at '$hostProject'."
}

$resolvedOutput = [System.IO.Path]::GetFullPath($OutputDir)
$tempArtifacts = Join-Path ([System.IO.Path]::GetTempPath()) ("desuwa-devbuild-" + [Guid]::NewGuid().ToString("N"))

try {
    Write-Host "==> Building Desuwa ($Configuration) -> $resolvedOutput" -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $resolvedOutput -Force | Out-Null

    & dotnet build $hostProject -c $Configuration -o $resolvedOutput --artifacts-path $tempArtifacts
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE."
    }

    $exePath = Join-Path $resolvedOutput "Desuwa.exe"
    if (-not (Test-Path $exePath)) {
        throw "Expected host binary '$exePath' was not produced."
    }

    if (-not $NoEnv) {
        [Environment]::SetEnvironmentVariable("DESUWA_DEV_BUILD_DIR", $resolvedOutput, "User")
        $env:DESUWA_DEV_BUILD_DIR = $resolvedOutput
        Write-Host "==> Set User environment variable DESUWA_DEV_BUILD_DIR = $resolvedOutput" -ForegroundColor Green
    }

    if ($PackLocalFeed) {
        $resolvedFeed = [System.IO.Path]::GetFullPath($LocalFeedDir)
        New-Item -ItemType Directory -Path $resolvedFeed -Force | Out-Null

        Write-Host "==> Packing Desuwa.Framework & Desuwa.Templates -> $resolvedFeed" -ForegroundColor Cyan
        & dotnet pack $frameworkProject -c Release -o $resolvedFeed --artifacts-path $tempArtifacts
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to pack Desuwa.Framework (exit code $LASTEXITCODE)."
        }

        & dotnet pack $templatesProject -c Release -o $resolvedFeed --artifacts-path $tempArtifacts
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to pack Desuwa.Templates (exit code $LASTEXITCODE)."
        }

        $sources = (& dotnet nuget list source --format Short) -join "`n"
        if ($sources -notmatch [Regex]::Escape($resolvedFeed)) {
            Write-Host "==> Registering local NuGet source 'DesuwaLocal' -> $resolvedFeed" -ForegroundColor Cyan
            & dotnet nuget add source $resolvedFeed --name DesuwaLocal
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to register local NuGet source (exit code $LASTEXITCODE)."
            }
        }

        $templatePkg = Get-ChildItem -Path $resolvedFeed -Filter "Desuwa.Templates.*.nupkg" |
            Sort-Object LastWriteTimeUtc -Descending |
            Select-Object -First 1
        if ($null -eq $templatePkg) {
            throw "Could not find packed Desuwa.Templates.*.nupkg in '$resolvedFeed'."
        }

        # --force can register the same local nupkg repeatedly. Match only the
        # package ID line, independent of the CLI's localized labels.
        $installed = & dotnet new uninstall
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to list installed templates (exit code $LASTEXITCODE)."
        }
        if ($installed -match '^\s*Desuwa\.Templates\s*$') {
            Write-Host "==> Removing existing Desuwa.Templates registrations" -ForegroundColor Cyan
            & dotnet new uninstall Desuwa.Templates
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to uninstall Desuwa.Templates (exit code $LASTEXITCODE)."
            }
        }

        Write-Host "==> Installing template package $($templatePkg.Name)" -ForegroundColor Cyan
        & dotnet new install $templatePkg.FullName
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to install template package (exit code $LASTEXITCODE)."
        }
    }

    Write-Host ""
    Write-Host "Desuwa dev build deployed successfully." -ForegroundColor Green
    Write-Host "  Host binary          : $exePath"
    if (-not $NoEnv) {
        Write-Host "  DESUWA_DEV_BUILD_DIR : $resolvedOutput"
        Write-Host "  Note: Restart Rider / Visual Studio / open terminals to pick up the updated environment variable." -ForegroundColor Yellow
    }
    if ($PackLocalFeed) {
        Write-Host "  Local NuGet feed     : $LocalFeedDir"
        Write-Host "  Create a plugin      : dotnet new desuwa-plugin -n MyPlugin"
    }
} finally {
    if (Test-Path $tempArtifacts) {
        Remove-Item -Recurse -Force $tempArtifacts -ErrorAction SilentlyContinue
    }
}
