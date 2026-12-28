<#
.SYNOPSIS
    Builds and runs MovieListing in a WSL container (wslc) using the existing Windows data and film folders.

.DESCRIPTION
    Requires wslc (included with WSL 2.9.3 or newer; run "wsl --update" to get it).
    The script builds the image from the Dockerfile, mounts the app-data and film folders, and publishes
    the web app on 127.0.0.1 (wslc's default port binding) so it stays local to this PC.
    Stop any Windows MovieListing app before starting the container: only one host should write catalog.db.

.EXAMPLE
    .\run-wslc.ps1

.EXAMPLE
    .\run-wslc.ps1 -FilmsPath 'E:\Movies' -CatalogFilmsPath 'E:\Movies' -Port 5187

.EXAMPLE
    .\run-wslc.ps1 -NoBuild
#>
[CmdletBinding()]
param(
    [string]$DataPath = (Join-Path $env:LOCALAPPDATA 'MovieListing'),
    [string]$FilmsPath = 'D:\Films',
    [string]$CatalogFilmsPath = '',
    [int]$Port = 5187,
    [string]$Image = 'movielisting:local',
    [string]$Name = 'movielisting',
    [string]$CaCertificatePath = '',
    [switch]$NoBuild,
    [switch]$Rebuild
)

$ErrorActionPreference = 'Continue'

function Remove-TrailingSeparator([string]$Path) {
    $trimmed = $Path.Trim().Trim('"').TrimEnd('\', '/')
    if ($trimmed -match '^[A-Za-z]:$') {
        return "$trimmed\"
    }

    return $trimmed
}

function Convert-ToPemCertificate([byte[]]$Bytes) {
    $text = [Text.Encoding]::ASCII.GetString($Bytes)
    if ($text -match '-----BEGIN CERTIFICATE-----') {
        return $text.Trim() + "`n"
    }

    $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($Bytes)
    $base64 = [Convert]::ToBase64String($certificate.RawData, [Base64FormattingOptions]::InsertLineBreaks)
    return "-----BEGIN CERTIFICATE-----`n$base64`n-----END CERTIFICATE-----`n"
}

function Prepare-CaCertificates([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) {
        throw "The CA certificate path '$Path' does not exist."
    }

    $staging = Join-Path $env:TEMP 'MovieListing-wslc-ca'
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -Recurse -Force -LiteralPath $staging
    }
    New-Item -ItemType Directory -Force -Path $staging | Out-Null

    $files = @()
    if (Test-Path -LiteralPath $Path -PathType Container) {
        $files = @(Get-ChildItem -LiteralPath $Path -File | Where-Object { $_.Extension -in '.cer', '.crt', '.pem' })
    }
    else {
        $files = @(Get-Item -LiteralPath $Path)
    }

    $index = 0
    foreach ($file in $files) {
        $index++
        $pem = Convert-ToPemCertificate ([IO.File]::ReadAllBytes($file.FullName))
        [IO.File]::WriteAllText((Join-Path $staging "custom-ca-$index.crt"), $pem, [Text.Encoding]::ASCII)
    }

    if ($index -eq 0) {
        throw "No .cer, .crt or .pem certificates were found at '$Path'."
    }

    return $staging
}

if (-not (Get-Command wslc -ErrorAction SilentlyContinue)) {
    throw 'wslc was not found. Update WSL with "wsl --update" (WSL 2.9.3 or newer includes wslc).'
}

$DataPath = Remove-TrailingSeparator $DataPath
$FilmsPath = Remove-TrailingSeparator $FilmsPath
if ([string]::IsNullOrWhiteSpace($CatalogFilmsPath)) {
    $CatalogFilmsPath = $FilmsPath
}
$CatalogFilmsPath = Remove-TrailingSeparator $CatalogFilmsPath

if (-not (Test-Path -LiteralPath $FilmsPath -PathType Container)) {
    throw "The film folder '$FilmsPath' does not exist. Pass -FilmsPath with your film folder."
}

New-Item -ItemType Directory -Force -Path $DataPath | Out-Null

$caStaging = ''
if (-not [string]::IsNullOrWhiteSpace($CaCertificatePath)) {
    $caStaging = Prepare-CaCertificates $CaCertificatePath
}

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $repoRoot
try {
    if (-not $NoBuild) {
        $buildArgs = @('build', '-t', $Image)
        if ($Rebuild) {
            $buildArgs += '--no-cache'
        }
        $buildArgs += '.'
        & wslc @buildArgs
        if ($LASTEXITCODE -ne 0) {
            throw "wslc build failed with exit code $LASTEXITCODE."
        }
    }

    # Replace a previous container from an earlier run (--rm removes it as soon as it stops).
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'SilentlyContinue'
    try {
        & wslc container stop $Name 2>$null | Out-Null
        & wslc container remove $Name 2>$null | Out-Null
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }

    $runArgs = @(
        'run', '-d', '--rm', '--name', $Name,
        '-p', "${Port}:5187"
    )
    if ($caStaging) {
        # Custom root CAs are installed with update-ca-certificates before the app starts.
        $runArgs += @('--entrypoint', '/bin/sh')
    }
    $runArgs += @(
        '-e', 'MovieListing__AppDataDirectory=/data',
        '-e', 'MovieListing__DefaultLibraryPath=/films',
        '-e', "MovieListing__PathMappings__0=$CatalogFilmsPath=/films",
        '-v', "${DataPath}:/data",
        '-v', "${FilmsPath}:/films"
    )
    if ($caStaging) {
        $runArgs += @('-v', "${caStaging}:/usr/local/share/ca-certificates:ro")
    }
    $runArgs += $Image
    if ($caStaging) {
        $runArgs += @('-c', 'update-ca-certificates >/dev/null 2>&1; exec dotnet MovieListing.Server.dll --urls http://0.0.0.0:5187')
    }
    & wslc @runArgs
    if ($LASTEXITCODE -ne 0) {
        throw "wslc run failed with exit code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}

Write-Host ''
Write-Host "MovieListing is starting at http://127.0.0.1:$Port"
Write-Host "  App data: $DataPath -> /data"
Write-Host "  Films:    $FilmsPath -> /films (catalog paths: $CatalogFilmsPath)"
if ($caStaging) {
    Write-Host "  Custom CA: $CaCertificatePath"
}
Write-Host "  Logs:     wslc container logs $Name"
Write-Host "  Stop:     wslc container stop $Name"
Write-Host 'Stop any Windows MovieListing app while this container is running.'
