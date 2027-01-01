$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('vb-clean-test-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $temporary 'source'
try {
    foreach ($relative in @('src\VideoBundle\VideoBundle.csproj','src\VideoBundle\bin\app.dll','src\VideoBundle\obj\paths.txt','src\VideoBundle\tools\ffmpeg\bin\ffmpeg.exe','src\VideoBundle\engine\VideoBundle.Downloader.exe','tools\__pycache__\test.pyc','models\bin\model.bin','.venv\bin\python','settings.json','README.md')) {
        $path = Join-Path $root $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
        Set-Content -LiteralPath $path -Value 'preserve-or-backup' -Encoding UTF8
    }
    $backup = Join-Path $temporary 'backup'
    $script = Join-Path $repository 'tools\clean-source.ps1'
    & $script -Root $root -BackupDir $backup -WhatIf | Out-Null
    if (Test-Path $backup) { throw 'WhatIf created backup.' }
    if (-not (Test-Path (Join-Path $root 'src\VideoBundle\bin\app.dll'))) { throw 'WhatIf moved files.' }
    $result = & $script -Root $root -BackupDir $backup -Confirm:$false
    if ($result.Moved -ne 4) { throw "Unexpected cleanup count: $($result.Moved)" }
    foreach ($relative in @('src\VideoBundle\engine\VideoBundle.Downloader.exe','models\bin\model.bin','.venv\bin\python','settings.json','README.md')) {
        if (-not (Test-Path (Join-Path $root $relative))) { throw "Protected file removed: $relative" }
    }
    if (-not (Test-Path (Join-Path $backup 'cleanup-manifest.json'))) { throw 'Missing rollback manifest.' }
    $manifest = Get-Content -LiteralPath (Join-Path $backup 'cleanup-manifest.json') -Raw | ConvertFrom-Json
    foreach ($entry in $manifest) {
        if (-not (Test-Path -LiteralPath $entry.Backup)) { throw 'Missing backup artifact.' }
        New-Item -ItemType Directory -Path (Split-Path -Parent $entry.Source) -Force | Out-Null
        Move-Item -LiteralPath $entry.Backup -Destination $entry.Source
    }
    if (-not (Test-Path (Join-Path $root 'src\VideoBundle\bin\app.dll'))) { throw 'Rollback failed.' }
    Write-Output 'PASS clean-source dry run, preservation and rollback'
} finally { if (Test-Path $temporary) { Remove-Item -LiteralPath $temporary -Recurse -Force } }
