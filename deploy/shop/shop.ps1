# The shop on Windows. People double-click open-shop.cmd in the main folder, which runs this file.
# It needs Docker Desktop and nothing else. For a script: shop.ps1 start | stop | backup | restore FILE | password NAME
param([string]$Action = 'menu', [string]$Value = '')
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$files = if ($env:PSE_SHOP_FILES) { $env:PSE_SHOP_FILES } else { Join-Path $root 'shop-files' }
$env:PSE_SHOP_FILES = $files.Replace('\', '/')
$secrets = Join-Path $files 'shop.env'
$project = if ($env:COMPOSE_PROJECT_NAME) { $env:COMPOSE_PROJECT_NAME } else { 'pse-shop' }

# Always both languages: this window has no switch, and some old consoles cannot draw Thai letters.
function Write-Both([string]$Thai, [string]$English, [string]$Color = 'White') { Write-Host "  $Thai" -ForegroundColor $Color; Write-Host "  $English" -ForegroundColor DarkGray; Write-Host '' }
function Stop-Here([string]$Thai, [string]$English) { Write-Both $Thai $English 'Yellow'; exit 1 }
# Windows PowerShell takes everything a program writes to its error stream for a failure, also progress. Only the exit code counts. It turns an empty line into the name of a class.
function Invoke-Docker { $ErrorActionPreference = 'Continue'; $said = & docker @args 2>&1 | ForEach-Object { "$_" } | Where-Object { $_ -ne 'System.Management.Automation.RemoteException' }; $script:code = $LASTEXITCODE; $said }
function Invoke-Shop { Invoke-Docker compose --env-file $secrets -f (Join-Path $PSScriptRoot 'compose.yml') @args }
function Get-Setting([string]$Name) { (Get-Content $secrets | Where-Object { $_ -like "$Name=*" } | Select-Object -First 1) -replace '^[^=]*=', '' }
function Get-Address { "http://localhost:$(Get-Setting 'PSE_SHOP_PORT')" }
function New-Secret { $b = New-Object byte[] 24; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); -join ($b | ForEach-Object { $_.ToString('x2') }) }
function Test-Port([int]$Port) { try { $l = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, $Port); $l.Start(); $l.Stop(); $true } catch { $false } }
function Test-HasData { Invoke-Docker volume inspect "${project}_data" | Out-Null; $code -eq 0 }

function Confirm-Docker {
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        Write-Both 'ยังไม่มีโปรแกรม Docker Desktop ในเครื่องนี้ ติดตั้งก่อน แล้วดับเบิลคลิกไฟล์นี้อีกครั้ง' 'Docker Desktop is not on this computer yet. Install it, then double-click this file again.' 'Yellow'
        Write-Host '  https://docs.docker.com/desktop/setup/install/windows-install/'
        exit 1
    }
    Invoke-Docker version | Out-Null # Fails when only the client is there.
    if ($code -eq 0) { return }
    Write-Both 'กำลังเปิด Docker Desktop รอสักครู่' 'Starting Docker Desktop. This takes a moment.'
    $desktop = Join-Path $env:ProgramFiles 'Docker\Docker\Docker Desktop.exe'
    if (Test-Path $desktop) { Start-Process $desktop }
    foreach ($i in 1..90) { Start-Sleep 2; Invoke-Docker version | Out-Null; if ($code -eq 0) { return } }
    Stop-Here 'Docker Desktop ยังไม่พร้อม เปิดโปรแกรม Docker Desktop เอง รอจนขึ้นว่า Engine running แล้วลองใหม่' 'Docker Desktop is not ready. Open it yourself, wait until it says "Engine running", then try again.'
}

function Initialize-Secrets {
    if (Test-Path $secrets) { return }
    # New passwords would not open the old data. Better to stop than to leave somebody in front of an empty shop.
    if (Test-HasData) { Stop-Here "ในเครื่องมีข้อมูลร้านอยู่แล้ว แต่ไม่พบไฟล์ $secrets ให้นำไฟล์เดิมกลับมาไว้ที่เดิมก่อน" "This computer has the data of a shop, but the file $secrets is missing. Put it back first." }
    $port = 8090; while (-not (Test-Port $port)) { $port++ }
    New-Item -ItemType Directory -Force (Join-Path $files 'backups') | Out-Null
    $lines = "PSE_SHOP_PORT=$port", "PSE_SHOP_DB_ADMIN_PASSWORD=$(New-Secret)", "PSE_SHOP_DB_OWNER_PASSWORD=$(New-Secret)", "PSE_SHOP_DB_APP_PASSWORD=$(New-Secret)", "PSE_SHOP_NOTIFICATION_SECRET=$(New-Secret)"
    [IO.File]::WriteAllLines($secrets, [string[]]$lines)
}
function Confirm-Installed { if (-not (Test-Path $secrets)) { Stop-Here 'ยังไม่ได้เปิดร้านในเครื่องนี้' 'There is no shop on this computer yet.' } }

function Start-Shop {
    Confirm-Docker
    Initialize-Secrets
    $log = Join-Path $files 'last-start.txt'
    if (Test-HasData) {
        Write-Both 'กำลังสำรองข้อมูลก่อนเปิดร้าน' 'Saving a backup before the shop opens.'
        Invoke-Shop run --rm backup now before-start | Out-File $log -Encoding utf8
        if ($code -ne 0) { Stop-Here "สำรองข้อมูลไม่สำเร็จ จึงยังไม่เปิดร้าน ดูรายละเอียดใน $log" "The backup did not work, so nothing was changed. See $log" }
    } else { Write-Both 'กำลังติดตั้งครั้งแรก ใช้เวลาประมาณ 5 ถึง 15 นาที ต้องต่ออินเทอร์เน็ต อย่าปิดหน้าต่างนี้' 'Installing for the first time. This takes about 5 to 15 minutes and needs the internet. Keep this window open.' }
    Invoke-Shop --profile tools build | Out-File $log -Append -Encoding utf8
    if ($code -ne 0) {
        Invoke-Docker image inspect pse-shop-api pse-shop-worker pse-shop-tools | Out-Null
        if ($code -ne 0) { Stop-Here "ติดตั้งไม่สำเร็จ ดูว่าต่ออินเทอร์เน็ตอยู่ แล้วลองใหม่ รายละเอียดอยู่ใน $log" "The installation did not work. Check the internet connection and try again. Details are in $log" }
        # A shop has to open on a morning without internet too.
        Write-Both 'อัปเดตโปรแกรมไม่ได้ จึงเปิดด้วยรุ่นที่มีอยู่' 'The program could not be updated, so the shop opens with the version that is here.' 'Yellow'
    }
    Invoke-Shop up -d --no-build --wait --wait-timeout 180 | Out-File $log -Append -Encoding utf8
    if ($code -ne 0) { Stop-Here "เปิดร้านไม่สำเร็จ รายละเอียดอยู่ใน $log" "The shop did not open. Details are in $log" }
    Write-Both "ร้านเปิดแล้วที่ $(Get-Address)" "The shop is open at $(Get-Address)" 'Green'
}
function Stop-Shop { Confirm-Docker; Confirm-Installed; Invoke-Shop down | Out-Null; Write-Both 'ปิดร้านแล้ว ข้อมูลยังอยู่ครบ' 'The shop is closed. All data is still there.' 'Green' }
function Save-Shop {
    Confirm-Docker; Confirm-Installed
    $said = Invoke-Shop exec -T backup sh /backup.sh now by-hand | Where-Object { $_ -like 'shop-*' }
    if ($code -ne 0) { Stop-Here 'สำรองข้อมูลไม่สำเร็จ ร้านต้องเปิดอยู่' 'The backup did not work. The shop has to be open.' }
    if (-not $said) { Stop-Here 'ยังไม่มีข้อมูลให้สำรอง' 'There is nothing to save yet.' }
    Write-Both "สำรองข้อมูลแล้ว: $(Join-Path $files "backups\$said")" 'Saved. Copy this file to a USB stick now and then. It holds everything about the shop, so keep it private.' 'Green'
}
function Restore-Shop([string]$File) {
    Confirm-Docker; Confirm-Installed
    $backups = Join-Path $files 'backups'
    if (-not (Test-Path (Join-Path $backups (Split-Path $File -Leaf)))) { Stop-Here "ไม่พบไฟล์นี้ใน $backups" "This file is not in $backups" }
    Write-Both 'กำลังกู้ข้อมูล ใช้เวลาประมาณหนึ่งนาที' 'Restoring. This takes about a minute.'
    Invoke-Shop stop api worker backup | Out-Null
    $said = Invoke-Shop run --rm backup restore (Split-Path $File -Leaf)
    $worked = $code
    Invoke-Shop up -d --no-build --wait --wait-timeout 180 | Out-Null
    if ($worked -eq 3) { Stop-Here 'สำรองข้อมูลปัจจุบันไม่สำเร็จ จึงยังไม่ได้กู้ข้อมูล' 'The present data could not be saved first, so nothing was changed.' }
    if ($worked -ne 0) { $said | Select-Object -Last 5 | ForEach-Object { Write-Host "  $_" }; Stop-Here 'กู้ข้อมูลไม่สำเร็จ ข้อมูลเดิมยังอยู่เหมือนเดิม' 'The file could not be restored. The shop is as it was before.' }
    Write-Both 'กู้ข้อมูลแล้ว ข้อมูลก่อนหน้านี้เก็บไว้ในไฟล์ที่ลงท้ายว่า before-restore' 'Restored. What was there before is kept in the file that ends in before-restore.' 'Green'
}
function Reset-Password([string]$Login) {
    Confirm-Docker; Confirm-Installed
    $said = Invoke-Shop run --rm --no-deps tools shop-password --login $Login | Where-Object { $_ -like 'New password:*' }
    if ($code -ne 0 -or -not $said) { Stop-Here 'ไม่พบชื่อนี้ หรือร้านยังไม่ได้เปิด' 'Nobody signs in with this name, or the shop is not open.' }
    Write-Both "รหัสผ่านใหม่: $("$said".Substring(14))" 'This is the new password. Change it under Settings, People after signing in.' 'Green'
}

switch ($Action) {
    'start' { Start-Shop }
    'stop' { Stop-Shop }
    'backup' { Save-Shop }
    'restore' { Restore-Shop $Value }
    'password' { Reset-Password $Value }
    'menu' {
        Start-Shop
        Start-Process (Get-Address)
        while ($true) {
            Write-Host '  ------------------------------------------------------------'
            Write-Host '  1  เปิดหน้าร้านในเบราว์เซอร์           Show the shop in the browser'
            Write-Host '  2  สำรองข้อมูลตอนนี้                  Save a backup now'
            Write-Host '  3  กู้ข้อมูลจากไฟล์สำรอง               Restore a backup'
            Write-Host '  4  ลืมรหัสผ่าน ตั้งรหัสใหม่             Set a new password'
            Write-Host '  5  ปิดร้าน                          Close the shop'
            Write-Host ''
            Write-Host '  กด Enter เพื่อปิดหน้าต่างนี้ ร้านจะยังเปิดอยู่   Press Enter to close this window. The shop stays open.'
            $choice = Read-Host '  1-5'
            Write-Host ''
            # A function that stops has said why. The menu goes on, so it runs in a PowerShell of its own.
            $run = { param($a, $v) & powershell -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath $a $v }
            switch ($choice) {
                '1' { Start-Process (Get-Address) }
                '2' { & $run 'backup' '' }
                '3' {
                    $all = @(Get-ChildItem (Join-Path $files 'backups') -Filter 'shop-*.dump' | Sort-Object Name -Descending | Select-Object -First 20)
                    for ($i = 0; $i -lt $all.Count; $i++) { Write-Host ("  {0,2}  {1}" -f ($i + 1), $all[$i].Name) }
                    Write-Both 'พิมพ์เลขของไฟล์ที่ต้องการ ข้อมูลตอนนี้จะถูกแทนที่ (และเก็บสำรองไว้ก่อน)' 'Type the number of the file. It replaces what is there now, which is saved first.' 'Yellow'
                    $n = 0; if ([int]::TryParse((Read-Host "  1-$($all.Count)"), [ref]$n) -and $n -ge 1 -and $n -le $all.Count) { & $run 'restore' $all[$n - 1].Name }
                }
                '4' { $login = Read-Host '  ชื่อที่ใช้เข้าระบบ / Sign-in name'; if ($login -match '^[A-Za-z0-9][A-Za-z0-9._@+-]{2,59}$') { & $run 'password' $login } }
                '5' { & $run 'stop' ''; exit 0 }
                '' { exit 0 }
            }
        }
    }
    default { Write-Host 'shop.ps1 start | stop | backup | restore FILE | password NAME'; exit 2 }
}
