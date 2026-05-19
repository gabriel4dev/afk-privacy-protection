<#
.SYNOPSIS
    Empaqueta y publica una nueva release de AFK Privacy Protection.

.DESCRIPTION
    Flujo end-to-end:
      1. dotnet publish self-contained single-file.
      2. vpk pack: genera Setup.exe + .nupkg full + delta + releases.json.
      3. vpk upload github: sube los artefactos al GitHub Release con la etiqueta dada.

.PARAMETER Version
    Versión semver (ej. 1.0.0, 1.0.1, 1.1.0). Si la versión ya existe
    en el repo, la upload falla — bumpealá manualmente.

.PARAMETER RepoUrl
    URL del repo de GitHub. Ej: https://github.com/USER/REPO

.PARAMETER GithubToken
    Personal Access Token con permisos de release (scope `repo`).
    Por seguridad, leélo de una variable de entorno en vez de pegarlo
    directo: $env:GITHUB_TOKEN.

.EXAMPLE
    # Publicar v1.0.1 al repo gabo/afk-privacy-protection.
    $env:GITHUB_TOKEN = "ghp_..."
    .\scripts\publish-release.ps1 -Version 1.0.1 -RepoUrl "https://github.com/gabo/afk-privacy-protection" -GithubToken $env:GITHUB_TOKEN

.NOTES
    Antes del primer release:
      • Asegurate que el repo GitHub existe.
      • Bumpeá la versión en src/AFKPrivacyProtection/AFKPrivacyProtection.csproj
        (Version, AssemblyVersion, FileVersion) para que coincida con -Version.
      • Si el repo es privado, también actualizá GitHubRepoUrl / GitHubAccessToken
        en src/AFKPrivacyProtection/Services/UpdateService.cs.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)]
    [string]$Version,

    [Parameter(Mandatory=$true)]
    [string]$RepoUrl,

    [Parameter(Mandatory=$true)]
    [string]$GithubToken
)

$ErrorActionPreference = 'Stop'

$ProjectFile  = "src\AFKPrivacyProtection\AFKPrivacyProtection.csproj"
$PublishDir   = "publish\win-x64"
$ReleaseDir   = "releases"
$AppId        = "AFKPrivacyProtection"
$MainExe      = "AFKPrivacyProtection.exe"
$Channel      = "win"  # canal por defecto de Velopack
$DotnetPath   = "C:\Program Files\dotnet\dotnet.exe"

Write-Host "=== Publicando versión $Version ===" -ForegroundColor Cyan

# Paso 1: clean previous publish (evita stale files en single-file).
if (Test-Path $PublishDir) { Remove-Item -Recurse -Force $PublishDir }

Write-Host "→ dotnet publish self-contained single-file..." -ForegroundColor Yellow
& $DotnetPath publish $ProjectFile `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $PublishDir `
    --nologo

if ($LASTEXITCODE -ne 0) { throw "dotnet publish falló" }

# Paso 2: vpk pack
Write-Host "→ vpk pack (Velopack)..." -ForegroundColor Yellow
& vpk pack `
    --packId $AppId `
    --packVersion $Version `
    --packDir $PublishDir `
    --mainExe $MainExe `
    --packTitle "AFK Privacy Protection" `
    --packAuthors "AFK Privacy Protection contributors" `
    --icon "src\AFKPrivacyProtection\Assets\app_icon.ico" `
    --channel $Channel `
    --outputDir $ReleaseDir

if ($LASTEXITCODE -ne 0) { throw "vpk pack falló" }

# Paso 3: vpk upload github
Write-Host "→ vpk upload github..." -ForegroundColor Yellow
& vpk upload github `
    --repoUrl $RepoUrl `
    --token $GithubToken `
    --tag "v$Version" `
    --releaseName "v$Version" `
    --channel $Channel `
    --publish `
    --outputDir $ReleaseDir

if ($LASTEXITCODE -ne 0) { throw "vpk upload falló" }

Write-Host ""
Write-Host "=== Release v$Version publicada con éxito ===" -ForegroundColor Green
Write-Host "GitHub Release: $RepoUrl/releases/tag/v$Version"
Write-Host ""
Write-Host "Para distribución directa, comparte:" -ForegroundColor Cyan
Write-Host "  $ReleaseDir\$AppId-$Version-win-Setup.exe   (instalador fresh)"
Write-Host ""
Write-Host "Los clientes ya instalados se actualizarán automáticamente al próximo arranque." -ForegroundColor Cyan
