[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$Root = '',
    [string]$BackupDir = ''
)
$ErrorActionPreference = 'Stop'
if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }
$Root = (Resolve-Path -LiteralPath $Root).Path.TrimEnd('\', '/')
if (-not (Test-Path -LiteralPath (Join-Path $Root 'src\VideoBundle\VideoBundle.csproj'))) {
    throw 'Expected a VideoBundle source root.'
}
if (-not $BackupDir) {
    $BackupDir = Join-Path (Split-Path -Parent $Root) ('VideoBundle-clean-backup-' + [guid]::NewGuid().ToString('N'))
}
$BackupDir = [IO.Path]::GetFullPath($BackupDir).TrimEnd('\', '/')
if ($BackupDir -eq $Root -or $BackupDir.StartsWith($Root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'BackupDir must be outside the source root.'
}
if (Test-Path -LiteralPath $BackupDir) { throw 'BackupDir must not already exist.' }
$items = @(Get-ChildItem -LiteralPath $Root -Force -Recurse | Where-Object {
    $_.FullName.Substring($Root.Length) -notmatch '[\\/](\.git|\.venv|venv|models)([\\/]|$)'
})
if (@($items | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count -gt 0) {
    throw 'Remove or inspect reparse points before cleaning.'
}
# Explicitly preserve the source-controlled downloader plus downloaded ASR runtime/model files.
$directories = @($items | Where-Object {
    $_.PSIsContainer -and ($_.Name -in @('bin','obj','__pycache__','dist','publish','.pytest_cache','.vs','.idea')) -and
    $_.FullName -notmatch '[\\/]tools[\\/]ffmpeg[\\/]bin$'
} | Sort-Object { $_.FullName.Length })
$selected = New-Object 'System.Collections.Generic.List[string]'
foreach ($dir in $directories) {
    if (-not @($selected | Where-Object { $dir.FullName.StartsWith($_ + '\', [StringComparison]::OrdinalIgnoreCase) }).Count) {
        $selected.Add($dir.FullName)
    }
}
$files = @($items | Where-Object { -not $_.PSIsContainer -and ($_.Extension -in @('.pyc','.pyo','.pdb','.cache','.tmp','.part') -or $_.FullName -eq (Join-Path $Root 'src\VideoBundle\tools\ffmpeg\bin\ffmpeg.exe')) })
foreach ($file in $files) {
    if (-not @($selected | Where-Object { $file.FullName.StartsWith($_ + '\', [StringComparison]::OrdinalIgnoreCase) }).Count) {
        $selected.Add($file.FullName)
    }
}
$moved = New-Object 'System.Collections.Generic.List[object]'
foreach ($path in $selected) {
    $relative = $path.Substring($Root.Length).TrimStart('\','/')
    $destination = Join-Path $BackupDir $relative
    if ($PSCmdlet.ShouldProcess($path, 'Move generated artifact to external rollback backup')) {
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        # Write recovery information before each move, including partially completed runs.
        $moved.Add([pscustomobject]@{ Source = $path; Backup = $destination })
        $moved.ToArray() | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $BackupDir 'cleanup-manifest.json') -Encoding UTF8
        Move-Item -LiteralPath $path -Destination $destination
    }
}
[pscustomobject]@{ Moved = $moved.Count; BackupDir = $BackupDir; Candidates = $selected.Count }
