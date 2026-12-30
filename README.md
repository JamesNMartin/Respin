# WinConvert

A video and audio converter for Windows. Drop in files or whole folders, pick a preset or format, press **Convert**.

- **Videos to MP4, MKV, WebM or MOV** with H.264, H.265 (HEVC), AV1, VP9, ProRes or lossless FFV1. Or change the
  container without re-encoding.
- **Uses your graphics card**: NVIDIA (NVENC), AMD (AMF) and Intel (Quick Sync) encoders are found automatically,
  with the CPU encoders HandBrake uses (x264, x265, SVT-AV1) for the best quality for the size.
- **Rips CDs, DVDs and Blu-rays** that aren't copy-protected, from a disc drive, an ISO image or a copied disc folder.
- **Sends results to your NAS**: finished files can go straight to a NAS over SMB, SFTP or FTP, sorted into folders for
  music, TV shows and videos, with upload progress.
- **Built-in presets** for general use, Discord and email size limits, YouTube, phones, TVs, consoles, media servers,
  editing and archiving.
- **Everything you need to adjust**: quality, bitrate or a target file size, resolution, black bar removal, rotation,
  frame rate, deinterlacing, denoising, sharpening, HDR (keep it or convert it to SDR), audio and subtitle tracks
  by language, burned-in subtitles, chapters and trimming.
- **42 audio formats**: MP3, AAC/M4A, FLAC, WAV, Opus, Ogg Vorbis, ALAC, WMA, M4B audiobooks, WavPack, TTA,
  Matroska, AIFF, Wave64, CAF, AU, VOC, AC-3, E-AC-3, DTS, TrueHD, MLP, aptX, aptX HD, SBC, LC3, AMR-NB/WB,
  Speex, G.711, G.722, G.723.1, GSM, iLBC, Codec 2, MP2, WebM, ADPCM WAV, ADX, RealAudio, DFPWM.
- **Converts many files at once**, keeps tags and album art, and never touches your originals. A canceled or failed
  conversion leaves no half-written files behind.

## Download

Get the latest version from the [Releases page](https://github.com/JamesNMartin/WinConvert/releases/latest). Take `x64` for
most PCs, or `arm64` for ARM PCs (such as Snapdragon laptops):

- **`WinConvert-<version>-x64-Setup.exe`** installs WinConvert for your account and adds it to the Start menu. It doesn't need
  administrator rights.
- **`WinConvert-<version>-x64-Portable.zip`** runs without installing: unzip it anywhere and run `WinConvert.exe`.

WinConvert tells you when a new version is out. Press **Update now** to download it and restart. You can turn this check
off, or check yourself, in **Settings** ▸ **About**. It asks GitHub for the newest version and sends nothing about you or
your files.

Windows may show a SmartScreen warning the first time, because WinConvert isn't code-signed. Choose
**More info** → **Run anyway**.

Requires Windows 10 version 2004 or later, or Windows 11. GPU encoding needs a recent graphics driver; AV1 on the GPU
needs an NVIDIA RTX 40 series or newer, AMD Radeon RX 7000 or newer, or Intel Arc.

## How to use

1. **Add files**: drag files or folders onto the window, or use **Add files** / **Add folder**. For a CD, DVD or
   Blu-ray, see [Ripping discs](#ripping-cds-dvds-and-blu-rays).
2. **Choose the video settings**: pick a preset from **Presets**, or choose the format and settings yourself.
3. **If your list also has audio files**, the button says **Next: audio settings**. It takes you to the **Audio**
   tab, where you choose the audio format; there you can also choose to keep only the sound of the videos.
4. **Choose where to save**: next to the originals, or in a folder you choose.
5. Press **Convert**. Videos and audio files convert together, each with their own settings. You can cancel at any
   time.

To turn videos into audio files (for example, the soundtrack as MP3), use the **Audio** tab.

The eye button on a video in the list shows a **preview** of one frame with your current settings, so you can check
cropping, size and burned-in subtitles before converting.

### Ripping CDs, DVDs and Blu-rays

1. Put the disc in the drive and press **Add disc**. No drive? Choose **Open other** there to open an ISO image or a
   folder copied from a disc, or drag either onto the window.
2. Tick the titles or tracks you want. On movie discs the longest title is ticked for you, as it's usually the movie;
   several titles of similar length are usually the episodes of a series.
3. Check the names. For music CDs you can type the artist, album and track names; they're filled in when the disc
   itself has them. They become the file names and tags.
4. Press **Add**, choose your settings and convert as usual. Titles keep their chapters and track languages. Files
   from a drive go in your Videos or Music folder unless you choose another.

**Copy-protected discs can't be read.** That includes most movies sold on DVD and Blu-ray. WinConvert doesn't break
copy protection; it tells you when a disc has it. Home movies, discs you burned yourself, many independent releases
and ordinary music CDs work.

If a music CD is scratched, WinConvert reads the damaged spots several times. It tells you if any couldn't be read, so
you know which track to listen to.

### Sending files to a NAS

1. Under **Save to**, tick **Also send to a NAS**. The first time, WinConvert asks for the details of your NAS. You can
   add more and change them later in **Settings** ▸ **NAS**.
2. Choose how to connect:
   - **SMB** is normal Windows file sharing. It's the easiest choice for most home NAS devices. Give the name of the
     shared folder, such as `media`.
   - **SFTP** is encrypted and also works well over the internet. Turn it on in your NAS's settings first. The first
     time, WinConvert shows the NAS's key and asks whether it's yours; later it warns you if the key changes.
   - **FTP isn't secure.** Your password and files are sent without encryption, so anyone on the same network could read
     them. WinConvert only uses it after you tick that you understand. Choose SMB or SFTP if your NAS has them.
3. Press **Test** to check the connection, then **Save**.
4. Press **Convert** as usual. Each file is uploaded as soon as it's converted, and the list shows its progress and
   speed.

Files are sorted for you: music goes in `Music\Artist\Album`, episodes in `TV Shows\Show\Season 01` (when the file name
has something like `Show S01E02`), and other videos in `Videos`. You can change these under **How files are sorted**.

The converted file also stays on your PC, unless you tick **Delete the copy on this PC once it's sent**. It's only
deleted after the upload has been checked. If an upload fails, the file is kept and you can press **Send again**. Your
NAS password is stored by Windows in Credential Manager, not in WinConvert's settings.

### Video settings

- **Video**: codec, encoder (automatic picks your GPU when it can), quality, speed, color depth, HDR and frame rate.
  *Constant quality* (RF) is best for most videos: lower numbers mean better quality and bigger files, and 18–24 is
  typical. *Target file size* is for upload limits.
- **Picture**: largest resolution (videos are never made bigger unless you allow it), the upscaler, crop, rotate
  and flip.
- **Filters**: deinterlace, denoise, sharpen, deblock, black and white.
- **Audio**: which tracks to keep (all, the first, or by language), codec, channels and bitrate. *Automatic* keeps each
  track as it is when the container supports it.
- **Subtitles**: which tracks to keep, burning them into the picture, and adding `Movie.srt` / `Movie.en.srt` files
  from the same folder. MP4 holds text subtitles only; picture-based ones (Blu-ray, DVD) need MKV or burning in.
- **More**: start and end times, chapters, metadata, web streaming optimization and GPU decoding.

The ⚙ button in the title bar opens **Settings**, where you can choose a light or dark theme and the window
background, turn on the File Explorer menu, and see the keyboard shortcuts.

## AI upscaling with an NVIDIA RTX graphics card

On PCs with an NVIDIA GeForce RTX card, WinConvert can make videos bigger with **RTX Video Super Resolution**, the
AI upscaler built into NVIDIA's graphics driver. It sharpens detail and cleans up compression blockiness instead of
just enlarging the picture. It's fast: about 137 frames a second from 1080p to 4K on an RTX 5060 Ti. Nothing extra
needs downloading; you only switch it on once:

1. Open the **NVIDIA App** and go to **System** → **Video**.
2. Under **RTX Video Enhancement**, turn on **Super Resolution**. **Auto** quality is fine; higher levels look a
   little better and work the graphics card harder.
3. In WinConvert, open **Video** → **Picture**, tick **Allow making videos bigger**, choose a larger resolution, and
   set **Upscaler** to **NVIDIA RTX Video Super Resolution (AI)**. The line under it says when it's ready.

Using the older NVIDIA Control Panel? The switch is under **Video** → **Adjust video image settings** →
**RTX video enhancement** → **Super resolution**. Settings ▸ **AI upscaling** shows whether it's working, with a
**Check again** button. If it isn't available, WinConvert uses the standard upscaler. On the command line, add
`--upscale --upscaler rtx`; `winconvert-cli encoders` shows whether it's ready.

Upscaling can't recreate detail that was never recorded, but RTX Video Super Resolution gets noticeably closer than
ordinary scaling, especially for low-resolution or heavily compressed videos.

## More features

- **Presets of your own**: save your settings with **Presets** → **Save current settings as a preset**. Video and audio
  presets are kept separately and work from the command line too.
- **File names from tags**: type a pattern under **File names**, such as `{artist} - {title}` or
  `{artist}\{album}\{track:00} {title}` (the `\` makes folders). Fields: `{name}` (the original name), `{title}`,
  `{artist}`, `{album}`, `{albumartist}`, `{track}`, `{disc}`, `{year}` and `{genre}`. A file missing a tag the
  pattern uses keeps its original name.
- **Quality check for audio**: converting can only keep or lose quality, never add it. When audio files are already
  compressed (MP3, AAC and the like), WinConvert marks choices that would make them bigger without sounding better.
- **After converting**: open the folder with the converted files, or move the originals to the Recycle Bin. An
  original is only moved once its conversion succeeded, and never from a drive without a Recycle Bin.
- **Right-click in File Explorer**: turn on **Convert with WinConvert** in Settings to send files and folders straight
  to WinConvert. On Windows 11 it's under **Show more options**. If WinConvert is already open, the files join its list.
- **Keyboard**: Ctrl+O adds files, Ctrl+Shift+O adds a folder, Ctrl+D adds a disc, Ctrl+Enter converts, Esc cancels, and Delete
  removes the selected files from the list.

## Command line

`winconvert-cli.exe`, in the `current` folder of the portable version or in
`%LOCALAPPDATA%\JamesNMartin.WinConvert\current` when installed, converts from scripts and the command
line with the same settings and presets:

```powershell
.\winconvert-cli convert "D:\Videos" -p "Fast 1080p" -o "D:\Converted"
.\winconvert-cli convert movie.mkv -f mkv --vcodec h265 --rf 20 --audio eng --subs eng
.\winconvert-cli convert clip.mov -f mp4 --target-size 9.5MB --res 720
.\winconvert-cli convert "D:\Music\Album" -f flac
.\winconvert-cli disc E:      # what's on a CD, DVD or Blu-ray; ISO images and disc folders work too
.\winconvert-cli convert E: --titles main -f mkv --subs all -o "D:\Movies"
.\winconvert-cli convert E: -f flac -o "D:\Music"
.\winconvert-cli nas          # your NAS connections; "help nas" shows how to add one
.\winconvert-cli convert "D:\Music\Album" -f flac --nas "My NAS"
.\winconvert-cli nas send "My NAS" "D:\Converted"
.\winconvert-cli presets      # your presets and the built-in ones
.\winconvert-cli encoders     # which CPU and GPU encoders work on this PC
.\winconvert-cli formats      # every format; "formats mp3" lists its quality settings
.\winconvert-cli probe movie.mkv
```

Run `winconvert-cli help convert` for every option. `--dry-run` shows what would happen without converting, and
`--json` prints a machine-readable report. Results go to stdout and progress to stderr. The exit code is 0 when
everything converted, 1 when some files failed, 2 for a mistake in the command, and 130 when stopped with Ctrl+C.

## Uninstall

If you added a NAS, remove it in Settings first, so its saved password is deleted. Then uninstall WinConvert in Windows
**Settings** ▸ **Apps** ▸ **Installed apps**. For the portable version, turn off the File Explorer menu in WinConvert's Settings
if you use it, then delete the folder.

To remove your settings and presets too, delete `%LOCALAPPDATA%\WinConvert`.

## License and credits

WinConvert is released under the [MIT License](LICENSE).

It converts with [FFmpeg](https://ffmpeg.org), included as a separate program under the GPL v3, together with x264,
x265, SVT-AV1, libvpx, dav1d, libass, libdvdread, libdvdnav, libbluray and other open-source libraries. Their licenses are in the app's
`ffmpeg\licenses` folder, and their exact source code is attached to each release as
`WinConvert-<version>-ffmpeg-sources.zip`.

NAS connections use [SSH.NET](https://github.com/sshnet/SSH.NET), [FluentFTP](https://github.com/robinrodricks/FluentFTP)
and [Bouncy Castle](https://www.bouncycastle.org), and installing and
updating uses [Velopack](https://velopack.io). Their licenses are in `THIRD-PARTY-NOTICES.txt`.

Building WinConvert yourself? See [BUILDING.md](BUILDING.md).
