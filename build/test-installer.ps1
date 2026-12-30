# Installs an older version, updates it through the app's own "Update now" button to the packages in dist/, and uninstalls
# it. Meant for a throwaway Windows machine such as a GitHub runner: it installs WinConvert for the current user.
param(
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$Version,
    [string]$Dist = "$PSScriptRoot/../dist",
    [string]$Screenshots = "$PSScriptRoot/../artifacts/screenshots"
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing

$root = "$env:LOCALAPPDATA\JamesNMartin.WinConvert"
$exe = "$root\current\WinConvert.exe"
$settings = "$env:LOCALAPPDATA\WinConvert"
$menu = 'HKCU:\Software\Classes\SystemFileAssociations\audio\shell\WinConvert.Convert'
if (Test-Path $root) { throw "WinConvert is already installed in $root." }
New-Item -ItemType Directory -Force $Screenshots | Out-Null

function Wait-Until([string]$What, [int]$Seconds, [scriptblock]$Test) {
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) {
        $result = & $Test
        if ($result) { return $result }
        Start-Sleep -Milliseconds 500
    }
    Save-Screen 'failure'
    Get-ChildItem $root -Recurse -Filter *.log -ErrorAction Ignore | ForEach-Object { Get-Content $_ -Tail 60 }
    throw "Timed out waiting for $What."
}

function Save-Screen([string]$Name) {
    try {
        $size = [System.Windows.Forms.SystemInformation]::VirtualScreen
        $image = [System.Drawing.Bitmap]::new($size.Width, $size.Height)
        $graphics = [System.Drawing.Graphics]::FromImage($image)
        $graphics.CopyFromScreen($size.Location, [System.Drawing.Point]::Empty, $size.Size)
        $image.Save("$Screenshots/$Runtime-$Name.png")
    } catch { Write-Warning "No screenshot: $_" }
}

function Get-App { Get-Process WinConvert -ErrorAction Ignore | Where-Object Path -eq $exe }

function Get-InstalledVersion {
    $file = "$root\current\sq.version"
    if (Test-Path $file) { ([xml](Get-Content $file -Raw)).package.metadata.version }
}

$old = '0.0.1'
$oldDir = "$PSScriptRoot/../artifacts/old"
& "$PSScriptRoot/package.ps1" -Runtime $Runtime -Version $old -OutDir $oldDir
$arch = $Runtime -replace '^win-'

Write-Host "Installing $old"
$setup = Start-Process "$oldDir/WinConvert-$old-$arch-Setup.exe" '--silent' -PassThru -Wait
if ($setup.ExitCode) { throw "Setup ended with $($setup.ExitCode)." }
if ((Get-InstalledVersion) -ne $old) { throw "Expected version $old, found '$(Get-InstalledVersion)'." }
$shortcut = "$([Environment]::GetFolderPath('Programs'))\WinConvert.lnk"
if (-not (Test-Path $shortcut)) { throw 'Setup made no Start menu shortcut.' }
& "$root\current\winconvert-cli.exe" formats | Out-Null
if ($LASTEXITCODE) { throw 'The installed command line does not start.' }
Get-App | Stop-Process -Force

New-Item -ItemType Directory -Force $settings | Out-Null
Set-Content "$settings\keep.txt" 'updating and uninstalling must not touch this folder'
New-Item "$menu\command" -Force -Value "`"$exe`" `"%1`"" | Out-Null

Write-Host "Updating to $Version"
$env:WINCONVERT_UPDATES = (Resolve-Path $Dist).Path
$first = Start-Process $exe -PassThru
$button = Wait-Until 'the update button' 90 {
    $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst('Children',
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $first.Id))
    if ($window) {
        $window.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, 'Update now'))
    }
}
Save-Screen 'update-available'
$button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Wait-Until "version $Version" 180 { (Get-InstalledVersion) -eq $Version } | Out-Null
Wait-Until 'the updated app to open' 60 { Get-App | Where-Object Id -ne $first.Id } | Out-Null
Start-Sleep 5
if (-not (Get-App)) { throw 'The updated app did not stay open.' }
Save-Screen 'updated'
Get-App | Stop-Process -Force

Write-Host 'Uninstalling'
$removal = Start-Process "$root\Update.exe" '--uninstall', '--silent' -PassThru -Wait
if ($removal.ExitCode) { throw "Uninstalling ended with $($removal.ExitCode)." }
Wait-Until 'the app to be removed' 60 { -not (Test-Path $exe) } | Out-Null
if (Test-Path $shortcut) { throw 'The Start menu shortcut is still there.' }
if (Test-Path $menu) { throw 'The File Explorer menu is still there.' }
if (-not (Test-Path "$settings\keep.txt")) { throw 'The settings folder was removed.' }
Write-Host 'Install, update and uninstall work.'
