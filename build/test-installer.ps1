# Installs an older version through the setup window, updates it through the app's own "Update now" button to the packages in dist/, and uninstalls
# it. Meant for a throwaway Windows machine such as a GitHub runner: it installs Respin for the current user.
param(
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$Version,
    [string]$Dist = "$PSScriptRoot/../dist",
    [string]$Screenshots = "$PSScriptRoot/../artifacts/screenshots"
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing

$root = "$env:LOCALAPPDATA\JamesNMartin.Respin"
$exe = "$root\current\Respin.exe"
$settings = "$env:LOCALAPPDATA\Respin"
$menu = 'HKCU:\Software\Classes\SystemFileAssociations\audio\shell\Respin.Convert'
if (Test-Path $root) { throw "Respin is already installed in $root." }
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

function Get-App { Get-Process Respin -ErrorAction Ignore | Where-Object Path -eq $exe }

# Waits for a control in any window of a program, found by its name for screen readers.
function Find-Control([string]$Name, [scriptblock]$Processes, [int]$Seconds = 90) {
    Wait-Until "'$Name'" $Seconds {
        foreach ($process in @(& $Processes)) {
            $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst('Children',
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id))
            if (-not $window) { continue }
            $control = $window.FindFirst('Descendants', [System.Windows.Automation.AndCondition]::new(
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $Name),
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::IsControlElementProperty, $true),
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
            if ($control -and $control.Current.IsEnabled) { return $control }
        }
    }
}

function Invoke-Control($Control) {
    $pattern = $null
    if ($Control.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pattern)) { $pattern.Toggle() }
    else { $Control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
}

function Get-UserPath { @([Environment]::GetEnvironmentVariable('Path', 'User') -split ';') -contains "$root\current" }

function Get-InstalledVersion {
    $file = "$root\current\sq.version"
    if (Test-Path $file) { ([xml](Get-Content $file -Raw)).package.metadata.version }
}

$old = '0.0.1'
$oldDir = "$PSScriptRoot/../artifacts/old"
& "$PSScriptRoot/package.ps1" -Runtime $Runtime -Version $old -OutDir $oldDir
$arch = $Runtime -replace '^win-'
$setupNew = (Resolve-Path "$Dist/Respin-$Version-$arch-Setup.exe").Path
$startMenu = "$([Environment]::GetFolderPath('Programs'))\Respin.lnk"
$desktop = "$([Environment]::GetFolderPath('DesktopDirectory'))\Respin.lnk"

Write-Host "Installing $old with the setup window"
$setup = Start-Process "$oldDir/Respin-$old-$arch-Setup.exe" -PassThru
# The window belongs to the app that Setup unpacks.
$window = { Get-Process Respin -ErrorAction Ignore | Where-Object Path -like '*\Respin-Setup-*' }
$install = Find-Control 'Install' $window
foreach ($name in 'Shortcut on the desktop', 'Convert with Respin in File Explorer', 'Use respin-cli from any command line') {
    Invoke-Control (Find-Control $name $window 10)
}
Start-Sleep 1
Save-Screen 'setup'
Invoke-Control $install
Find-Control 'Open Respin' $window 180 | Out-Null
Save-Screen 'setup-done'
if ((Get-InstalledVersion) -ne $old) { throw "Expected version $old, found '$(Get-InstalledVersion)'." }
foreach ($file in $startMenu, $desktop, $menu) { if (-not (Test-Path $file)) { throw "Setup didn't make $file." } }
if ((Get-Item -LiteralPath "$menu\command").GetValue('') -ne "`"$exe`" `"%1`"") { throw 'The File Explorer menu opens the wrong program.' }
if (-not (Get-UserPath)) { throw 'Setup did not add the search path.' }
& "$root\current\respin-cli.exe" formats | Out-Null
if ($LASTEXITCODE) { throw 'The installed command line does not start.' }
Invoke-Control (Find-Control 'Close' $window 10)
if (-not $setup.WaitForExit(30000)) { throw 'Setup did not end.' }
if ($setup.ExitCode) { throw "Setup ended with $($setup.ExitCode)." }
if (Get-ChildItem $env:TEMP -Filter 'Respin-Setup-*') { throw 'Setup left its temporary files behind.' }

New-Item -ItemType Directory -Force $settings | Out-Null
Set-Content "$settings\keep.txt" 'updating and uninstalling must not touch this folder'

Write-Host "Updating to $Version in the app"
$env:RESPIN_UPDATES = (Resolve-Path $Dist).Path
$first = Start-Process $exe -PassThru
$button = Find-Control 'Update now' { $first }
Start-Sleep 3
Save-Screen 'update-available'
Invoke-Control $button
Wait-Until "version $Version" 180 { (Get-InstalledVersion) -eq $Version } | Out-Null
Wait-Until 'the updated app to open' 60 { Get-App | Where-Object Id -ne $first.Id } | Out-Null
Start-Sleep 5
if (-not (Get-App)) { throw 'The updated app did not stay open.' }
Save-Screen 'updated'
Get-App | Stop-Process -Force

Write-Host 'Installing without a window'
$other = Join-Path $env:TEMP 'respin-other-files'
New-Item -ItemType Directory -Force $other | Out-Null
Set-Content "$other\mine.txt" 'must survive'
if (-not (Start-Process $setupNew '--silent', '--installto', $other -PassThru -Wait).ExitCode) { throw 'Setup installed over a folder with other files.' }
if (-not (Test-Path "$other\mine.txt")) { throw 'Setup removed files that are not its own.' }
$setup = Start-Process $setupNew '--silent' -PassThru -Wait
if ($setup.ExitCode) { throw "Setup ended with $($setup.ExitCode)." }
if ((Get-InstalledVersion) -ne $Version) { throw "Expected version $Version, found '$(Get-InstalledVersion)'." }
foreach ($file in $startMenu, $desktop, $menu) { if (-not (Test-Path $file)) { throw "Installing again removed $file." } }

Write-Host 'Uninstalling'
$removal = Start-Process "$root\Update.exe" '--uninstall', '--silent' -PassThru -Wait
if ($removal.ExitCode) { throw "Uninstalling ended with $($removal.ExitCode)." }
Wait-Until 'the app to be removed' 60 { -not (Test-Path $exe) } | Out-Null
foreach ($file in $startMenu, $desktop, $menu) { if (Test-Path $file) { throw "$file is still there." } }
if (Get-UserPath) { throw 'The search path still has the folder.' }
if (-not (Test-Path "$settings\keep.txt")) { throw 'The settings folder was removed.' }
Write-Host 'Install, update and uninstall work.'
