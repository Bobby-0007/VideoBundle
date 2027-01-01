[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tests = Join-Path $root 'tests'
$scripts = @(Get-ChildItem -LiteralPath $root -Filter '*.ps1' -File -Recurse -Force)
foreach ($script in $scripts) {
    $tokens = $null; $errors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref]$tokens, [ref]$errors) | Out-Null
    if ($errors.Count) { throw "PowerShell syntax error in $($script.FullName): $($errors[0].Message)" }
}
Write-Host "PASS parsed $($scripts.Count) PowerShell scripts"
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    $sdk = Join-Path (Split-Path $root) '.vb-dotnet8'
    if (Test-Path (Join-Path $sdk 'dotnet.exe')) {
        $env:PATH = "$sdk;$env:PATH"
        $env:DOTNET_ROOT = $sdk
        if ((Test-Path (Join-Path (Split-Path $root) '.vb-nuget')) -and -not $env:NUGET_PACKAGES) {
            $env:NUGET_PACKAGES = Join-Path (Split-Path $root) '.vb-nuget'
        }
        $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    }
}
if ($dotnet) {
    $project = Join-Path $tests 'VideoBundle.Tests.csproj'
    if (!(Test-Path $project)) { throw "Required test project missing: $project" }
    dotnet test $project -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed ($LASTEXITCODE)" }
} else {
    Write-Host 'SKIP dotnet tests: dotnet SDK not found'
}

$hostExe = (Get-Process -Id $PID).Path
$suitePath = Join-Path $tests 'test_clean-source.ps1'
if (!(Test-Path -LiteralPath $suitePath -PathType Leaf)) { throw 'Required test suite missing: test_clean-source.ps1' }
& $hostExe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $suitePath
if ($LASTEXITCODE -ne 0) { throw "test_clean-source.ps1 failed ($LASTEXITCODE)" }

# Exercise the verifier without downloading binaries or touching the actual publish directory.
$verify = Join-Path $PSScriptRoot 'verify-release.ps1'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('vb-release-' + [guid]::NewGuid())
function Assert-Rejected([string]$Expected) {
    try { & $verify -ReleaseDir $fixture | Out-Null }
    catch {
        if (!$_.Exception.Message.Contains($Expected)) { throw }
        return
    }
    throw "Release verification accepted invalid fixture: $Expected"
}
try {
    $files = @(
        'VideoBundle.exe','engine/VideoBundle.Downloader.exe','tools/ffmpeg/bin/ffmpeg.exe',
        'asr/crispasr.exe','asr/openblas.dll','asr/cohere-transcribe-2-nano-q4_k.gguf',
        'asr/LICENSE','asr/THIRD_PARTY_NOTICES.txt','LICENSE','NOTICE.md',
        'licenses/BBDown-LICENSE.txt','licenses/QRCoder-LICENSE.txt',
        'licenses/FFMPEG-NOTICE.txt','licenses/FFmpeg-GPLv3.txt',
        'licenses/CrispASR-LICENSE.txt','licenses/CrispASR-THIRD_PARTY_NOTICES.txt',
        'licenses/Cohere-Transcribe-2-NANO-LICENSE.txt','doc/images/example.png','doc/images/example.svg'
    )
    foreach ($file in $files) {
        New-Item -Path (Join-Path $fixture $file) -ItemType File -Value 'fixture' -Force | Out-Null
    }
    $mzFixture = [byte[]]::new(1024)
    $mzFixture[0] = 0x4d; $mzFixture[1] = 0x5a
    [IO.File]::WriteAllBytes((Join-Path $fixture 'tools/ffmpeg/bin/ffmpeg.exe'), $mzFixture)
    [IO.File]::WriteAllBytes((Join-Path $fixture 'asr/crispasr.exe'), $mzFixture)
    [IO.File]::WriteAllBytes((Join-Path $fixture 'asr/openblas.dll'), $mzFixture)
    $ggufFixture = [byte[]]::new(1024)
    $ggufFixture[0] = 0x47; $ggufFixture[1] = 0x47; $ggufFixture[2] = 0x55; $ggufFixture[3] = 0x46
    [IO.File]::WriteAllBytes((Join-Path $fixture 'asr/cohere-transcribe-2-nano-q4_k.gguf'), $ggufFixture)
    Set-Content -LiteralPath (Join-Path $fixture 'README.md') -Value '<img src="./doc/images/example.png"> ![test](doc/images/example.svg) ![remote](https://example.org/img.png)'
    & $verify -ReleaseDir $fixture
    foreach ($file in 'doc/images/example.png','doc/images/example.svg','licenses/BBDown-LICENSE.txt','asr/crispasr.exe','asr/cohere-transcribe-2-nano-q4_k.gguf','asr/THIRD_PARTY_NOTICES.txt') {
        $path = Join-Path $fixture $file
        $saved = [IO.File]::ReadAllBytes($path)
        Remove-Item -LiteralPath $path
        Assert-Rejected $file
        [IO.File]::WriteAllBytes($path, $saved)
    }
    foreach ($name in 'settings.json','cookies-test.txt','worker.pyc','VideoBundle.pdb','build.cache','__pycache__','.cache','cache') {
        $path = Join-Path $fixture "asr/$name"
        $type = if ($name -in '__pycache__','.cache','cache') { 'Directory' } else { 'File' }
        New-Item -Path $path -ItemType $type | Out-Null
        Assert-Rejected $name
        Remove-Item -LiteralPath $path -Force
    }
    Write-Host 'PASS release fixture and invalid release cases'
} finally {
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force }
}
