# Token Usage installer for Windows 10/11 (x64 and ARM64). No admin rights needed.
#   Install:    irm https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.ps1 | iex
#   Uninstall:  & ([scriptblock]::Create((irm https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.ps1))) -Uninstall
param([switch]$Uninstall)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # makes Invoke-WebRequest much faster on Windows PowerShell 5.1

$Repo     = 'Its-Aditya-Singhal/TokenUsage'
$Dir      = Join-Path $env:LOCALAPPDATA 'Programs\TokenUsage'
$Exe      = Join-Path $Dir 'TokenUsage.exe'
$Shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Token Usage.lnk'
$RunKey   = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Say($msg) { Write-Host "==> $msg" -ForegroundColor Cyan }

Get-Process -Name TokenUsage -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

if ($Uninstall) {
    Remove-Item $Dir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $Shortcut -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty -Path $RunKey -Name 'TokenUsage' -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $env:APPDATA 'TokenUsage') -Recurse -Force -ErrorAction SilentlyContinue
    Say 'Token Usage removed.'
    return
}

$arm = ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') -or ($env:PROCESSOR_ARCHITEW6432 -eq 'ARM64')
$Arch = if ($arm) { 'arm64' } else { 'x64' }
$Url = "https://github.com/$Repo/releases/latest/download/TokenUsage-windows-$Arch.zip"

[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$Tmp = Join-Path ([IO.Path]::GetTempPath()) ("TokenUsage-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $Tmp | Out-Null
try {
    Say "Downloading Token Usage for Windows ($Arch)..."
    $Zip = Join-Path $Tmp 'TokenUsage.zip'
    Invoke-WebRequest -Uri $Url -OutFile $Zip -UseBasicParsing
    Expand-Archive -Path $Zip -DestinationPath (Join-Path $Tmp 'out') -Force

    Say "Installing to $Dir..."
    New-Item -ItemType Directory -Path $Dir -Force | Out-Null
    Copy-Item -Path (Join-Path $Tmp 'out\*') -Destination $Dir -Recurse -Force
    Get-ChildItem $Dir -Recurse | Unblock-File
} finally {
    Remove-Item $Tmp -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not (Test-Path $Exe)) { throw "The download did not contain TokenUsage.exe." }

# Start menu shortcut, so it can be found by searching "Token Usage".
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($Shortcut)
$lnk.TargetPath = $Exe
$lnk.WorkingDirectory = $Dir
$lnk.Description = 'AI token spend at the edge of your screen'
$lnk.Save()

Start-Process -FilePath $Exe
Say 'Done. Move the pointer to the right edge of your main screen, a little above the middle.'
Say 'Settings and Quit are also in the tray icon menu (bottom right, maybe under the ^ arrow).'
