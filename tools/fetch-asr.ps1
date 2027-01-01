[CmdletBinding()]
param(
    [string]$Destination = '',
    [string]$CrispVersion = 'v0.8.61',
    [string]$CrispUrl = '',
    [string]$CrispSha256 = '35DCB2920A5B0F8F2F9C4F70245BAA3BA02B3AD67658E6415273898BB9AE7DEE',
    [string]$ModelUrl = '',
    [string]$ModelSha256 = '8371A9B6F043166D2775094DE78BF070F949959ABB5739BE247C5300B8DEB3B6',
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $Destination) { $Destination = Join-Path $repoRoot 'src\VideoBundle\asr' }
$Destination = [IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Path $Destination -Force | Out-Null

function Get-Sha256([string]$Path) {
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash
}

function Get-RemoteFile([string]$Name, [string[]]$Urls, [string]$ExpectedSha) {
    $target = Join-Path $env:TEMP ('vb-' + [guid]::NewGuid().ToString('N') + '-' + $Name)
    foreach ($url in $Urls) {
        if (-not $url) { continue }
        Write-Host "Downloading $Name from $url"
        try {
            $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
            if ($curl) {
                & $curl.Source -L --fail --retry 3 --connect-timeout 20 -o $target $url
                if ($LASTEXITCODE -ne 0) { throw "curl exit code $LASTEXITCODE" }
            } else {
                $oldProgress = $ProgressPreference
                $ProgressPreference = 'SilentlyContinue'
                try { Invoke-WebRequest -Uri $url -OutFile $target -UseBasicParsing -TimeoutSec 600 } finally { $ProgressPreference = $oldProgress }
            }
            $actual = Get-Sha256 $target
            if ($ExpectedSha -and $actual -ne $ExpectedSha.ToUpperInvariant()) {
                throw "SHA-256 mismatch: expected $ExpectedSha, got $actual"
            }
            return $target
        } catch {
            Write-Warning "Download failed from ${url}: $($_.Exception.Message)"
            if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force -ErrorAction SilentlyContinue }
        }
    }
    throw "Could not download $Name from any source."
}

$crispZip = Join-Path $Destination 'crispasr-windows-x86_64-cpu.zip'
if ($Force -or -not (Test-Path -LiteralPath (Join-Path $Destination 'crispasr.exe')) -or -not (Test-Path -LiteralPath (Join-Path $Destination 'openblas.dll')) -or -not (Test-Path -LiteralPath (Join-Path $Destination 'LICENSE')) -or -not (Test-Path -LiteralPath (Join-Path $Destination 'THIRD_PARTY_NOTICES.txt'))) {
    $crispUrls = @(
        $CrispUrl,
        "https://github.com/CrispStrobe/CrispASR/releases/download/$CrispVersion/crispasr-windows-x86_64-cpu.zip",
        "https://gh-proxy.com/https://github.com/CrispStrobe/CrispASR/releases/download/$CrispVersion/crispasr-windows-x86_64-cpu.zip",
        "https://ghfast.top/https://github.com/CrispStrobe/CrispASR/releases/download/$CrispVersion/crispasr-windows-x86_64-cpu.zip"
    )
    $downloaded = Get-RemoteFile 'crispasr-windows-x86_64-cpu.zip' $crispUrls $CrispSha256
    $extractRoot = Join-Path $env:TEMP ('vb-crisp-' + [guid]::NewGuid().ToString('N'))
    try {
        Expand-Archive -LiteralPath $downloaded -DestinationPath $extractRoot -Force
        $crispDir = Get-ChildItem -LiteralPath $extractRoot -Directory | Select-Object -First 1
        if (-not $crispDir) { $crispDir = Get-Item -LiteralPath $extractRoot }
        foreach ($name in @('crispasr.exe', 'openblas.dll', 'LICENSE', 'THIRD_PARTY_NOTICES.txt')) {
            $source = Join-Path $crispDir.FullName $name
            if (-not (Test-Path -LiteralPath $source)) { throw "Missing $name in CrispASR archive." }
            Copy-Item -LiteralPath $source -Destination (Join-Path $Destination $name) -Force
        }
    } finally {
        Remove-Item -LiteralPath $extractRoot -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $downloaded -Force -ErrorAction SilentlyContinue
    }
}

$modelPath = Join-Path $Destination 'cohere-transcribe-2-nano-q4_k.gguf'
$needModel = $Force -or -not (Test-Path -LiteralPath $modelPath)
if (-not $needModel) {
    $expected = $ModelSha256.ToUpperInvariant()
    $actual = Get-Sha256 $modelPath
    if ($actual -ne $expected) {
        Write-Warning "Existing model SHA-256 differs from pinned value; downloading a fresh copy."
        $needModel = $true
    }
}
if ($needModel) {
    $modelUrls = @(
        $ModelUrl,
        'https://hf-mirror.com/cstr/cohere-transcribe-2.0-nano-GGUF/resolve/main/cohere-transcribe-2-nano-q4_k.gguf',
        'https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF/resolve/main/cohere-transcribe-2-nano-q4_k.gguf'
    )
    $downloaded = Get-RemoteFile 'cohere-transcribe-2-nano-q4_k.gguf' $modelUrls $ModelSha256
    Move-Item -LiteralPath $downloaded -Destination $modelPath -Force
}

$missing = @()
foreach ($name in @('crispasr.exe', 'openblas.dll', 'cohere-transcribe-2-nano-q4_k.gguf', 'LICENSE', 'THIRD_PARTY_NOTICES.txt')) {
    $p = Join-Path $Destination $name
    if (-not (Test-Path -LiteralPath $p) -or (Get-Item -LiteralPath $p).Length -le 0) { $missing += $name }
}
if ($missing.Count -gt 0) { throw ('ASR fetch incomplete, missing: ' + ($missing -join ', ')) }
[pscustomobject]@{
    Destination = $Destination
    CrispAsr = Join-Path $Destination 'crispasr.exe'
    OpenBlas = Join-Path $Destination 'openblas.dll'
    Model = $modelPath
    ModelBytes = (Get-Item -LiteralPath $modelPath).Length
}
