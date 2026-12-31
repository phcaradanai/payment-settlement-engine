# Windows entry point. Runs scripts/pse.sh with the shell that ships with Git for Windows.
$git = (Get-Command git -ErrorAction SilentlyContinue).Source
$sh = if ($git) { Join-Path (Split-Path (Split-Path $git)) 'bin\sh.exe' }
if (-not $sh -or -not (Test-Path $sh)) { $sh = Join-Path $env:ProgramFiles 'Git\bin\sh.exe' }
if (-not (Test-Path $sh)) { Write-Error 'Git for Windows is needed (it brings the shell this script uses).'; exit 1 }
& $sh (Join-Path $PSScriptRoot 'pse.sh').Replace('\', '/') @args
exit $LASTEXITCODE
