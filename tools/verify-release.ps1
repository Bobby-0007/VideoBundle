[CmdletBinding()]
param([Alias('Path','Root')][string]$ReleaseDir)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ReleaseDir)) { $ReleaseDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist/VideoBundle' }
$root = (Resolve-Path -LiteralPath $ReleaseDir).ProviderPath
$required = @(
    'VideoBundle.exe', 'engine/VideoBundle.Downloader.exe', 'tools/ffmpeg/bin/ffmpeg.exe',
    'asr/crispasr.exe', 'asr/openblas.dll', 'asr/cohere-transcribe-2-nano-q4_k.gguf',
    'asr/LICENSE', 'asr/THIRD_PARTY_NOTICES.txt',
    'README.md', 'LICENSE', 'NOTICE.md',
    'licenses/BBDown-LICENSE.txt', 'licenses/QRCoder-LICENSE.txt',
    'licenses/FFMPEG-NOTICE.txt', 'licenses/FFmpeg-GPLv3.txt',
    'licenses/CrispASR-LICENSE.txt', 'licenses/CrispASR-THIRD_PARTY_NOTICES.txt',
    'licenses/Cohere-Transcribe-2-NANO-LICENSE.txt'
)
foreach ($item in $required) {
    $path = Join-Path $root $item
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or !(Get-Item -LiteralPath $path).Length) {
        throw "Missing or empty release file: $item"
    }
}
$readme = Get-Content -LiteralPath (Join-Path $root 'README.md') -Raw -Encoding UTF8
$images = '(?i)<img\b[^>]*?\bsrc\s*=\s*["''](?<url>[^"'']+)["'']|!\[[^\]]*\]\(\s*(?:<(?<url>[^>]+)>|(?<url>[^\s)]+))'
$prefix = $root.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
foreach ($exe in 'tools/ffmpeg/bin/ffmpeg.exe','asr/crispasr.exe','asr/openblas.dll') {
    $path = Join-Path $root $exe
    $item = Get-Item -LiteralPath $path
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($item.Length -lt 1024 -or $bytes[0] -ne 0x4d -or $bytes[1] -ne 0x5a) {
        throw "Invalid Windows binary at $exe"
    }
}
$model = Join-Path $root 'asr/cohere-transcribe-2-nano-q4_k.gguf'
$modelItem = Get-Item -LiteralPath $model
$modelHead = [IO.File]::ReadAllBytes($model)
if ($modelItem.Length -lt 1024 -or $modelHead[0] -ne 0x47 -or $modelHead[1] -ne 0x47 -or $modelHead[2] -ne 0x55 -or $modelHead[3] -ne 0x46) {
    throw 'Invalid GGUF model at asr/cohere-transcribe-2-nano-q4_k.gguf'
}
foreach ($match in [regex]::Matches($readme, $images)) {
    $ref = $match.Groups['url'].Value
    if ($ref -match '^(https?://|data:|//|#)') { continue }
    $relative = [uri]::UnescapeDataString(($ref -split '[?#]',2)[0])
    $path = [IO.Path]::GetFullPath([IO.Path]::Combine($root, $relative))
    if (!$path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or !(Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "README image missing or outside release: $ref"
    }
}
Get-ChildItem -LiteralPath $root -Recurse -Force | ForEach-Object {
    if ($_.Name -match '^(settings([._-]|$)|cookies?|__pycache__$|\.?cache$|\..+_cache$)|\.(pyc|pyo|pdb|cache)$') {
        throw "Forbidden release artifact: $($_.FullName)"
    }
}
Write-Output "Release verification passed: $root"
