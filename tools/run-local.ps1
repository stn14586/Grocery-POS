# Run Grocery POS straight from this source folder (for testing changes on the shop PC).
#
#   tools\run-local.ps1            back up the database, then start the app from source
#   tools\run-local.ps1 -Update    first get the latest code from GitHub (git pull), then the same
#
# It uses the SAME database as the installed app (%LOCALAPPDATA%\GroceryPOS\pos.db),
# so bills and stock carry over. The installed copy is stopped first, because only
# one copy can use port 8765. Every start makes a backup in ...\GroceryPOS\backups.
param([switch]$Update)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Say($msg) { Write-Host "`n== $msg" -ForegroundColor Cyan }

# 1. Latest code
if ($Update) {
    Say "Getting the latest code from GitHub"
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        if (Test-Path "C:\Program Files\Git\cmd\git.exe") { $env:Path = "C:\Program Files\Git\cmd;$env:Path" }
        else { throw "Git is not installed." }
    }
    git pull --ff-only
    if ($LASTEXITCODE -ne 0) { throw "git pull failed. Nothing was changed; the app was not started." }
}

# 2. Stop the installed app (or an older source copy) that holds port 8765
Say "Stopping any running Grocery POS"
Get-Process GroceryPOS -ErrorAction SilentlyContinue | Stop-Process -Force
$c = Get-NetTCPConnection -LocalPort 8765 -State Listen -ErrorAction SilentlyContinue
if ($c) {
    $p = Get-Process -Id $c[0].OwningProcess -ErrorAction SilentlyContinue
    if ($p -and $p.Path -like "$root\*") { Stop-Process -Id $p.Id -Force }
    elseif ($p -and $p.ProcessName -eq "python") { Stop-Process -Id $p.Id -Force }
    else { throw "Port 8765 is used by another program ($($p.ProcessName)). Close it and try again." }
}
Start-Sleep -Seconds 1

# 3. Back up the database before anything touches it
$data = if ($env:POS_DATA_DIR) { $env:POS_DATA_DIR } else { Join-Path $env:LOCALAPPDATA "GroceryPOS" }
$db = Join-Path $data "pos.db"
if (Test-Path $db) {
    $bdir = Join-Path $data "backups"
    New-Item -ItemType Directory -Force $bdir | Out-Null
    $stamp = Get-Date -Format "yyyy-MM-dd_HHmmss"
    foreach ($f in Get-ChildItem "$db*") {
        Copy-Item $f.FullName (Join-Path $bdir ($f.Name -replace '^pos\.db', "pos-before-local-$stamp.db"))
    }
    Say "Database backed up to $bdir\pos-before-local-$stamp.db"
    # keep the last 20 of these start-up backups
    Get-ChildItem "$bdir\pos-before-local-*.db" | Sort-Object Name -Descending | Select-Object -Skip 20 |
        ForEach-Object { Remove-Item "$($_.FullName)*" -Force }
} else {
    Say "No database yet at $db (a new one will be made)"
}

# 4. Python environment (made once, then reused)
$py = Join-Path $root ".venv\Scripts\python.exe"
if (-not (Test-Path $py)) {
    Say "Setting up Python packages (first time only)"
    # Prefer the per-user Python 3.12 (the "python" on PATH may be the Microsoft Store stub)
    $base = Join-Path $env:LOCALAPPDATA "Programs\Python\Python312\python.exe"
    if (Test-Path $base) { & $base -m venv .venv }
    elseif (Get-Command py -ErrorAction SilentlyContinue) { & py -3.12 -m venv .venv }
    else { & python -m venv .venv }
    if (-not (Test-Path $py)) { throw "Could not make the Python environment. Is Python 3.12 installed?" }
}
& $py -m pip install --disable-pip-version-check -q -r requirements.txt pytest httpx
if ($LASTEXITCODE -ne 0) { throw "Installing Python packages failed (internet needed the first time)." }

# 5. Start
Say "Starting Grocery POS from source - keep this window open. Close it to stop the app."
& $py run.py
