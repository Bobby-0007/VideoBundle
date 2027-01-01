[CmdletBinding()]
param(
    [string]$Version = '9.0.2',
    [string]$Url = 'https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/ffmpeg-9.0.2-essentials_build.zip',
    [string]$Sha256 = '60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba',
    [string]$Destination = (Join-Path $PSScriptRoot '..\src\VideoBundle\tools\ffmpeg\bin')
)

$ErrorActionPreference = 'Stop'
$archive = Join-Path ([IO.Path]::GetTempPath()) ("VideoBundle-ffmpeg-{0}.zip" -f $Version)
$extract = Join-Path ([IO.Path]::GetTempPath()) ("VideoBundle-ffmpeg-{0}" -f ([Guid]::NewGuid().ToString('N')))

try {
    Write-Host "Downloading FFmpeg $Version from $Url"
    Invoke-WebRequest -Uri $Url -OutFile $archive -UseBasicParsing
    if ($Sha256) {
        $actual = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        if ($actual -ne $Sha256.ToUpperInvariant()) {
            throw "FFmpeg archive SHA-256 mismatch. Expected $Sha256, got $actual"
        }
    } else {
        Write-Warning 'No archive SHA-256 was supplied. Pin Sha256 in CI or pass it explicitly for a release build.'
    }

    Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
    # The upstream Windows archive does not consistently carry license files.
    # The repository keeps the third-party notice and source URL in licenses/FFMPEG-NOTICE.txt.
    $ffmpeg = Get-ChildItem -LiteralPath $extract -Filter 'ffmpeg.exe' -File -Recurse | Select-Object -First 1
    if (-not $ffmpeg) { throw 'The downloaded archive does not contain ffmpeg.exe' }

    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    Copy-Item -LiteralPath $ffmpeg.FullName -Destination (Join-Path $Destination 'ffmpeg.exe') -Force
    $versionText = & (Join-Path $Destination 'ffmpeg.exe') -version 2>&1 | Select-Object -First 1
    Write-Host "Installed $versionText"
    Write-Host "FFmpeg path: $(Join-Path $Destination 'ffmpeg.exe')"
}
finally {
    Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $extract -Recurse -Force -ErrorAction SilentlyContinue
}
