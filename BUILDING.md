# Building Respin

Respin was called WinConvert before its first release. The solution, projects and namespaces still have that name.

## Requirements

- .NET 10 SDK
- Docker Desktop, to build the bundled FFmpeg

## Build and run

```powershell
.\build\ffmpeg\build.ps1          # once, to build the bundled FFmpeg; add -Clean to rebuild every library
dotnet build src/WinConvert/WinConvert.csproj -p:Platform=x64
.\src\WinConvert\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\Respin.exe
```

The app is unpackaged and self-contained for the Windows App SDK, so the output folder runs as-is.
Open `WinConvert.slnx` in Visual Studio to debug. Files or folders passed on the command line are added to the queue;
if Respin is already running, a second launch hands its files to the open window and exits.

`dotnet publish` of the app also publishes `respin-cli.exe` into the same folder, sharing its .NET runtime.
To run the CLI from source:

```powershell
dotnet run --project src/WinConvert.Cli -- convert song.wav -f flac
```

`RESPIN_FFMPEG` (a folder with `ffmpeg.exe` and `ffprobe.exe`) and `RESPIN_PRESETS` (a presets file) make the CLI
use something other than its built-in FFmpeg and `%LOCALAPPDATA%\Respin\presets.json`; the tests use them.
`RESPIN_NAS` (a file) does the same for `nas.json`, in the app too.

## Discs

`src/WinConvert.Core/Discs` finds and lists discs. DVDs and Blu-rays are read by FFmpeg (`-f dvdvideo` and `bluray:`).
Audio CDs are read by Respin itself through Windows' CD-ROM device calls (`CdDrive`), because FFmpeg can't do that on
Windows; `CdRipper` writes a temporary WAV that then goes through the normal audio conversion. Copy-protected discs are
detected and refused.

To try a real drive letter without a drive, mount a DVD or Blu-ray ISO in File Explorer. Audio CDs can't be mounted that way.

## NAS

`src/WinConvert.Core/Nas` holds the connections (`NasStore`), their passwords (`NasSecrets`, in Windows Credential
Manager as `Respin:nas:<id>`), the folder patterns (`NasOrganizer`) and the uploads (`NasUploader`). SFTP uses
SSH.NET, FTP uses FluentFTP, and SMB uses Windows' own file sharing through `WNetAddConnection2` and UNC paths.

- Files are uploaded as `.respin-<id>.part`, checked by size, then renamed. Failed and canceled uploads remove the
  part file. If the NAS can no longer be reached, the next successful upload in the same run of the app removes it.
- Dropped connections are retried up to three times. Wrong passwords, missing folders and changed host keys aren't.
- `NasConnection.Validate` refuses FTP until `InsecureAccepted` is set, so neither the app nor the CLI can skip the
  warning.

When adding or updating a NuGet package that ships with the app, update `THIRD-PARTY-NOTICES.txt`.

## Bundled FFmpeg

Respin uses only the FFmpeg in its own `ffmpeg\` folder; it never looks for one on the PC. Release builds fail
if it hasn't been built; Debug builds warn, and the app then shows that its engine is missing.

`build\ffmpeg\build.ps1` builds a pinned upstream FFmpeg release with a few small patches in Docker,
cross-compiling it and its libraries from checksum-verified downloads (each with a backup download location):

- **Video:** x264 (8/10-bit), x265 (8/10/12-bit), SVT-AV1, libvpx (VP8/VP9), dav1d (AV1 decoding).
- **GPU:** NVIDIA NVENC/NVDEC (nv-codec-headers), AMD AMF headers, Intel oneVPL (Quick Sync), D3D11VA/DXVA2 decoding
  and Media Foundation. The GPU drivers provide the runtimes, so nothing GPU-specific ships.
- **Subtitles and color:** libass with FreeType, FriBidi and HarfBuzz (DirectWrite fonts), zimg (HDR tone mapping).
- **Discs:** libdvdread and libdvdnav (DVD), libbluray (Blu-ray), without libdvdcss, libaacs or any other
  decryption library. The stock libraries would load those if they were installed on the PC, but Respin refuses
  copy-protected discs before reading them.
- **Audio:** LAME, Opus, Vorbis, Speex, opencore-amr, vo-amrwbenc, GSM, Codec 2, LC3, iLBC, zlib.

Networking and capture devices are left out. `build/ffmpeg/patches/` holds our own changes to FFmpeg, applied
during the build:

- `0001`: adds a `mode=nvidia` option to the `scale_d3d11` filter that switches on the NVIDIA driver's RTX Video Super
  Resolution (the same Direct3D 11 stream extension Chromium and VLC use), and makes the filter's output textures
  work on NVIDIA drivers. No NVIDIA SDK or file is involved.
- `0002`: lists Blu-ray playlists from 10 seconds long instead of 3 minutes, and logs the chapters and track languages
  of the chosen one, which FFmpeg otherwise doesn't report.
- `0003`: gives DVD subtitles that are stored after their video time to arrive, so burned-in subtitles aren't late.

The first build takes a while; later runs reuse finished libraries from a Docker volume (`-Clean` rebuilds
everything). It writes:

- `build/ffmpeg/out/win-x64/`: `ffmpeg.exe`, `ffprobe.exe`, their DLLs, `licenses/` and `BUILDINFO.txt`.
  The app build copies this folder in.
- `build/ffmpeg/out/sources/`: the exact source archives used.

**License.** The build uses `--enable-gpl --enable-version3` because of x264 and x265, so it is GPL v3; the other
libraries are LGPL, BSD, MIT or similar. FFmpeg runs as a separate program, so Respin's own code stays MIT. Anyone distributing Respin must include the `licenses` folder (the app
build does this) and offer the `sources` archives with each release (the release workflow does this).

## Tests

```powershell
$env:RESPIN_TEST_FFMPEG = "$PWD\build\ffmpeg\out\win-x64"; dotnet test tests/WinConvert.Core.Tests
```

The tests also run `respin-cli.exe` as a separate process and check its output, files and exit codes.
They generate sample audio and video with a full FFmpeg installed on the PC (letterboxed, interlaced and HDR videos
with two audio languages, subtitles and chapters), convert them with the FFmpeg under test into every audio format
and preset and every video container and CPU codec, and check the results with ffprobe. Disc tests use the small DVD and
Blu-ray in `Discs/discs.zip` (generated test patterns) and a simulated CD drive. The Blu-ray conversions and subtitle timing run only with
`RESPIN_TEST_FFMPEG`, because they need our patches. GPU encoder tests run only
when this PC's graphics card supports them. Without `RESPIN_TEST_FFMPEG`, the installed FFmpeg is tested.

Uploads to real SFTP, FTP and SMB servers are tested only when `RESPIN_TEST_NAS` is set. `tests/nas-servers` has
all three in one container; the second one only allows keyboard-interactive sign-in:

```powershell
docker build -t respin-nas-test tests/nas-servers
docker run -d --rm --name respin-nas-test -p 127.0.0.1:2222:22 -p 127.0.0.1:2121:21 -p 127.0.0.1:21100-21119:21100-21119 -p 127.0.0.1:4450:445 respin-nas-test
docker run -d --rm --name respin-nas-kbd -e KEYBOARD_ONLY=1 -p 127.0.0.1:2223:22 respin-nas-test
net use \\127.0.0.1\media nas-test-password /user:nas /tcpport:4450 /persistent:no
$env:RESPIN_TEST_NAS = "127.0.0.1"; dotnet test tests/WinConvert.Core.Tests --filter NasServerTests
```

Windows uses port 445 itself, so `net use /tcpport` (Windows 11 24H2 or later) connects to the container's port first.
For the key sign-in tests, set `RESPIN_TEST_NAS_KEY` to a private key file and pass its public key to the first
container with `-e PUBLIC_KEY=...`.

## Releases

`.github/workflows/release.yml` builds Respin on GitHub Actions:

- **Every pull request** builds and tests both architectures. The packages are kept as artifacts of the run.
- **Every push to `main`** does the same and then publishes a GitHub release, unless only `.md` files changed. Its version
  is the one in `Directory.Build.props`, or the one after the newest release when that is as high. Raise the version
  there for a new major or minor version.
- **Run the workflow by hand** from the Actions tab with a version such as `1.2.0`, or `1.2.0-beta.1` for a pre-release, to
  publish that one. Without a version it only builds and tests.

It builds FFmpeg on Linux with the same Docker script (cached until `build/ffmpeg` changes) and runs the tests on Windows.
`build/package.ps1` then makes the downloads with [Velopack](https://velopack.io): a setup program, a portable zip, and the
`.nupkg` packages and `releases.<runtime>.json` list that the updater reads. Keep those files on the release, or
installed copies can't update to it.

### Setup

`Respin-<version>-<arch>-Setup.exe` is `src/WinConvert.Setup`, a small program that carries Velopack's installer. It unpacks
the app without FFmpeg into a temporary folder and starts it with `--setup <installer>`, which shows `SetupWindow`.
`Services/Installation.cs` then runs Velopack's installer silently and sets up the shortcuts, File Explorer menu and search
path that were chosen. With `--silent` there is no window.

Velopack empties a folder it installs over, and uninstalling removes everything in it. `InstallFolder` therefore refuses
folders with other files. Keep every way to install going through it.

### Updates

`Services/Updater.cs` asks the GitHub repository that built the app (`RepositoryUrl` in `Directory.Build.props`) for a newer release when the app starts (unless switched off) and from Settings. Nothing is
downloaded until **Update now** is pressed. Pre-releases are never offered. A copy run from a build folder has no updater, so
it doesn't show these settings.

- Setup installs to `%LOCALAPPDATA%\JamesNMartin.Respin` unless another folder is chosen. The package id gives the folder its name, so never change it:
  installed copies would no longer update. Settings are in `%LOCALAPPDATA%\Respin` and stay when uninstalling.
- GitHub sends requests for a renamed repository on to its new name, so installed copies keep updating after a rename. That
  stops if another repository takes the old name.
- `RESPIN_UPDATES` (a folder with the packages and list) makes the app update from there instead of GitHub.
  `build/test-installer.ps1` uses it to install, update and uninstall the real packages in every build.
- Update `Velopack` in `WinConvert.csproj` and `$vpkVersion` in `build/package.ps1` together.

## Layout

| Path | What |
|---|---|
| `src/WinConvert.Core` | Audio formats, video engine (`Video/`: encoders, command builder, presets), disc reading (`Discs/`), NAS uploads (`Nas/`), probing, naming, presets |
| `src/WinConvert.Cli` | `respin-cli.exe` |
| `src/WinConvert.Setup` | The setup program people download |
| `src/WinConvert` | WinUI 3 app (MVVM with CommunityToolkit.Mvvm) |
| `build/package.ps1`, `build/test-installer.ps1` | Setup program and update packages, and their test |
| `tests/WinConvert.Core.Tests` | xUnit tests against real FFmpeg, including the CLI |
| `build/ffmpeg` | Docker build of the bundled FFmpeg |
| `build/icon` | App icon: SVG sources, and `render.mjs`, which turns them into `WinConvert.ico` and `WinConvert.png` |
| `.github/workflows` | Release build |
