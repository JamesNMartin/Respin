# Makes what people download from a published app folder, into dist/: a setup program, a portable zip, and the package and
# list that installed copies update from. See "Releases" in BUILDING.md.
param(
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$Version,
    [string]$AppDir = "$PSScriptRoot/../publish/Respin",
    [string]$OutDir = "$PSScriptRoot/../dist",
    # A repository URL. The release there is used to make a small update package holding only what changed since.
    [string]$PreviousReleases
)
$ErrorActionPreference = 'Stop'
$vpkVersion = '1.2.161' # the same version as the Velopack package in WinConvert.csproj
$tools = Join-Path $PSScriptRoot "../artifacts/vpk-$vpkVersion"
$vpk = Join-Path $tools ($IsLinux ? 'vpk' : 'vpk.exe')
if (-not (Test-Path $vpk)) {
    dotnet tool install vpk --version $vpkVersion --tool-path $tools
    if ($LASTEXITCODE) { throw 'The packaging tool could not be installed.' }
}

$work = Join-Path $PSScriptRoot "../artifacts/package-$Runtime-$Version"
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force $work, $OutDir | Out-Null

if ($PreviousReleases) {
    $token = $env:GH_TOKEN ? @('--token', $env:GH_TOKEN) : @()
    & $vpk download github --repoUrl $PreviousReleases --channel $Runtime -o $work @token
    if ($LASTEXITCODE) { Write-Warning 'No earlier release could be downloaded, so this one gets only the full update package.' }
}

# The id names the install folder in %LOCALAPPDATA%, and is also in InstallFolder.cs. It must never become plain "Respin": that folder holds the
# user's settings, and uninstalling removes the whole install folder.
$id = 'JamesNMartin.Respin'
$package = @(
    'pack', '--packId', $id, '--packVersion', $Version, '--packDir', $AppDir, '--mainExe', 'Respin.exe'
    '--packTitle', 'Respin', '--packAuthors', 'James Martin', '--icon', "$PSScriptRoot/../src/WinConvert/Assets/WinConvert.ico"
    '--runtime', $Runtime, '--channel', $Runtime, '--shortcuts', 'StartMenuRoot', '-o', $work
)
if ($IsLinux) { $package = @('[win]') + $package }
& $vpk @package
if ($LASTEXITCODE) { throw 'Packaging failed.' }

$arch = $Runtime -replace '^win-'

# Velopack's installer has no window for choices. It goes into our setup program, which shows the app's setup window. The
# installer ends with the package, where the setup program finds the app.
$installer = Get-Item "$work/$id-$Runtime-Setup.exe"
$nupkg = Get-Item "$work/$id-$Version-$Runtime-full.nupkg"
$stream = [IO.File]::OpenRead($installer)
try {
    $stream.Position = $stream.Length - $nupkg.Length
    if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash $nupkg).Hash) { throw 'The installer does not end with the package.' }
} finally { $stream.Dispose() }
$project = "$PSScriptRoot/../src/WinConvert.Setup"
Remove-Item -Recurse -Force "$project/obj/Release", "$project/bin/Release" -ErrorAction Ignore
dotnet publish "$project/WinConvert.Setup.csproj" -c Release -r $Runtime -o "$work/setup" "-p:Version=$Version" "-p:Payload=$installer" "-p:PackageLength=$($nupkg.Length)"
if ($LASTEXITCODE) { throw 'The setup program could not be built.' }
Copy-Item "$work/setup/Respin-Setup.exe" "$OutDir/Respin-$Version-$arch-Setup.exe"
Copy-Item "$work/$id-$Runtime-Portable.zip" "$OutDir/Respin-$Version-$arch-Portable.zip"

# The list also names the downloaded earlier package, which isn't part of this release.
$list = Get-Content "$work/releases.$Runtime.json" -Raw | ConvertFrom-Json
$list.Assets = @($list.Assets | Where-Object Version -eq $Version)
if (-not ($list.Assets | Where-Object Type -eq 'Full')) { throw 'The update list has no full package for this version.' }
$list.Assets | ForEach-Object { Copy-Item "$work/$($_.FileName)" $OutDir }
ConvertTo-Json $list -Depth 10 | Set-Content "$OutDir/releases.$Runtime.json"

Remove-Item -Recurse -Force $work
Get-ChildItem $OutDir -File | ForEach-Object { '{0}  {1:N1} MB' -f $_.Name, ($_.Length / 1MB) }
