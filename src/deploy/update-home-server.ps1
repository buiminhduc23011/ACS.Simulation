#Requires -Version 5.1
$ErrorActionPreference = 'Stop'

Write-Host "Connecting to home-server to update the simulator from /tmp/simulator-update..." -ForegroundColor Cyan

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

& ssh -o BatchMode=yes home-server $sshCommand.Replace("`r", "")

if ($LASTEXITCODE -eq 0) {
    Write-Host "`nSuccessfully updated and restarted ACS Simulator on home-server!" -ForegroundColor Green
} else {
    throw "Failed to update the simulator on home-server."
}
