#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
$ScriptDir = $PSScriptRoot

Write-Host "========================================================" -ForegroundColor Cyan
Write-Host "|    ACS Simulator - Home Server One-Click Deploy      |" -ForegroundColor Cyan
Write-Host "========================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Build the Simulator
Write-Host "[1/3] Building Simulator for Linux..." -ForegroundColor Yellow
$buildScript = Join-Path $ScriptDir 'build-simulator.ps1'
& $buildScript -SelfContained $true -Runtime linux-x64 -OutputDir dist-simulator-linux
if ($LASTEXITCODE -ne 0) { throw "Build failed!" }

# 2. SCP to home-server
Write-Host "`n[2/3] Transferring package to home-server..." -ForegroundColor Yellow
$distPath = Join-Path $ScriptDir '..\dist-simulator-linux'
ssh -o BatchMode=yes home-server "rm -rf /tmp/simulator-update"
if ($LASTEXITCODE -ne 0) { throw "Could not clean remote staging directory!" }
scp -r -o BatchMode=yes "$distPath" home-server:/tmp/simulator-update
if ($LASTEXITCODE -ne 0) { throw "SCP transfer failed!" }

# 3. Apply changes via SSH (không cần sudo: service chạy user ducne + Restart=always)
Write-Host "`n[3/3] Installing and restarting service on home-server..." -ForegroundColor Yellow
$sshCommand = @'
set -e
cd /home/ducne/acs-simulator
STAMP=$(date +%Y%m%d-%H%M%S)
rm -rf dist-simulator.new
cp -a /tmp/simulator-update dist-simulator.new
mkdir -p dist-simulator.new/server/data
cp -a dist-simulator/server/data/. dist-simulator.new/server/data/
chmod +x dist-simulator.new/server/ACS.Simulator.API
mv dist-simulator dist-simulator.old-$STAMP
mv dist-simulator.new dist-simulator
PID=$(pgrep -f "/home/ducne/acs-simulator/dist-simulator/server/ACS.Simulator.API" | head -n1 || true)
if [ -n "$PID" ]; then kill "$PID"; fi
sleep 8
systemctl status acs-simulator --no-pager | head -n 6
curl -fsS http://127.0.0.1:9060/api/pump/state > /dev/null
echo "API OK, backup=dist-simulator.old-$STAMP"
'@
$cleanSshCommand = $sshCommand.Replace("`r", "")
& ssh -o BatchMode=yes home-server $cleanSshCommand

if ($LASTEXITCODE -eq 0) {
    Write-Host "`nSuccessfully updated and restarted ACS Simulator on home-server!" -ForegroundColor Green
} else {
    throw "Failed to restart the simulator on home-server."
}
