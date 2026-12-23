using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using WinConvert.Core.Discs;
using WinConvert.Core.Video;

namespace WinConvert.Core.Tests;

public sealed class DiscFixture : IDisposable
{
    public FfmpegLocator.FfmpegPaths Paths { get; }
    public bool HasOwnFfmpeg { get; }
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "WinConvertDiscs", Guid.NewGuid().ToString("N"), "disc's [tëst], folder");

    public DiscFixture()
    {
        var underTest = Environment.GetEnvironmentVariable("WINCONVERT_TEST_FFMPEG");
        HasOwnFfmpeg = !string.IsNullOrWhiteSpace(underTest);
        Paths = FfmpegLocator.Find(HasOwnFfmpeg ? underTest : null, includeAppFolder: false) ?? throw new InvalidOperationException("FFmpeg not found.");
        ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "Discs", "discs.zip"), Dir);
    }

    public string At(string name) => Path.Combine(Dir, name);

    public string CopyOf(string folder)
    {
        var copy = At($"{folder}-{Guid.NewGuid():N}");
        foreach (var file in Directory.EnumerateFiles(At(folder), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(At(folder), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        return copy;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(Dir)!, true); } catch { }
    }
}

public sealed class MovieDiscTests(DiscFixture fx) : IClassFixture<DiscFixture>
{
    private DiscScanner Scanner => new(fx.Paths.Ffmpeg);

    private static VideoOptions Options(string container) => VideoPresets.Default.Options with
    {
        Container = VideoCatalog.FindContainer(container)!, Codec = VideoCodec.H264, Encoder = EncoderPreference.Cpu, Speed = 1,
        AudioTracks = TrackSelection.All, Subtitles = TrackSelection.All, BurnIn = BurnIn.None, Crop = CropMode.Auto,
    };

    private static VideoEncoder X264 => VideoCatalog.Encoders.First(e => e.FfmpegName == "libx264");

    private async Task<(MediaInfo Result, string? Note)> ConvertAsync(DiscTitle title, VideoOptions options)
    {
        var info = await new MediaProber(fx.Paths.Ffprobe).ProbeAsync(title.Source);
        var output = fx.At($"{Guid.NewGuid():N}.{options.Container.Extension}");
        var note = await new VideoConverter(fx.Paths.Ffmpeg).ConvertAsync(fx.At("virtual.disc"), output, info, options, X264);
        return (await new MediaProber(fx.Paths.Ffprobe).ProbeAsync(output), note);
    }

    [Theory]
    [InlineData("dvd", DiscKind.Dvd)]
    [InlineData("dvd.iso", DiscKind.Dvd)]
    [InlineData(@"dvd\VIDEO_TS", DiscKind.Dvd)]
    [InlineData(@"dvd\VIDEO_TS\VIDEO_TS.IFO", DiscKind.Dvd)]
    [InlineData("bluray", DiscKind.BluRay)]
    [InlineData("bluray.iso", DiscKind.BluRay)]
    [InlineData(@"bluray\BDMV", DiscKind.BluRay)]
    [InlineData(@"bluray\BDMV\index.bdmv", DiscKind.BluRay)]
    public void Discs_are_recognized(string path, DiscKind kind) => Assert.Equal(kind, DiscScanner.Locate(fx.At(path))?.Kind);

    [Fact]
    public void Other_folders_and_images_are_not_discs()
    {
        var iso = fx.At("random.iso");
        File.WriteAllBytes(iso, new byte[100_000]);
        Assert.Null(DiscScanner.Locate(iso));
        Assert.Null(DiscScanner.Locate(fx.Dir));
        Assert.Null(DiscScanner.Locate(fx.At("missing")));
    }

    [Theory]
    [InlineData("dvd")]
    [InlineData("dvd.iso")]
    [InlineData(@"dvd\VIDEO_TS")]
    public async Task Dvd_titles_are_listed(string path)
    {
        var disc = await Scanner.ScanAsync(fx.At(path));
        Assert.Equal("dvd", disc.Name);
        Assert.Equal([1, 2], disc.Titles.Select(t => t.Number));
        Assert.True(disc.Titles[0].IsMain);
        Assert.Equal(3, disc.Titles[0].ChapterCount);
        Assert.InRange(disc.Titles[0].Duration.TotalSeconds, 11.5, 12.5);
        Assert.InRange(disc.Titles[1].Duration.TotalSeconds, 3.5, 4.5);
    }

    [Theory]
    [InlineData("dvd")]
    [InlineData("dvd.iso")]
    public async Task Dvd_converts_with_tracks_languages_chapters_and_crop(string path)
    {
        var disc = await Scanner.ScanAsync(fx.At(path));
        var (result, _) = await ConvertAsync(disc.Titles[0], Options("mkv"));
        Assert.Equal("h264", result.Video!.Codec);
        Assert.Equal(360, result.Video.DisplayHeight);
        Assert.Equal(["ac3", "flac"], result.AudioTracks.Select(a => a.Codec));
        Assert.Equal(["eng", "fre"], result.AudioTracks.Select(a => a.Language));
        Assert.Equal("eng", Assert.Single(result.SubtitleTracks).Language);
        Assert.Equal(3, result.ChapterCount);
        Assert.InRange(result.Duration!.Value.TotalSeconds, 11.5, 12.6);
    }

    [Fact]
    public async Task Dvd_subtitles_burn_in_and_trimming_works()
    {
        var disc = await Scanner.ScanAsync(fx.At("dvd.iso"));
        var options = Options("mp4") with { BurnIn = BurnIn.First, Start = TimeSpan.FromSeconds(5), End = TimeSpan.FromSeconds(9) };
        var (result, _) = await ConvertAsync(disc.Titles[0], options);
        Assert.Empty(result.SubtitleTracks);
        Assert.Equal([0, 3], result.ChapterStarts.Select(c => Math.Round(c.TotalSeconds)));
        Assert.InRange(result.Duration!.Value.TotalSeconds, 3.5, 4.8);
    }

    [Theory]
    [InlineData(null, 0.5, 1.5)]
    [InlineData(5, 0.5, 1.5)]
    public async Task Dvd_subtitles_appear_on_time(int? start, double hidden, double shown)
    {
        if (!fx.HasOwnFfmpeg) return;
        var disc = await Scanner.ScanAsync(fx.At("dvd.iso"));
        var info = await new MediaProber(fx.Paths.Ffprobe).ProbeAsync(disc.Titles[0].Source);
        var options = Options("mp4") with { BurnIn = BurnIn.First, Crop = CropMode.None, Start = start is { } s ? TimeSpan.FromSeconds(s) : null };
        var output = fx.At($"{Guid.NewGuid():N}.mp4");
        await new VideoConverter(fx.Paths.Ffmpeg).ConvertAsync(fx.At("x.disc"), output, info, options, X264);
        Assert.False(await HasBrightTextAsync(output, hidden));
        Assert.True(await HasBrightTextAsync(output, shown));
    }

    private async Task<bool> HasBrightTextAsync(string video, double at)
    {
        var raw = fx.At($"{Guid.NewGuid():N}.raw");
        await FfmpegRunner.RunAsync(fx.Paths.Ffmpeg,
            ["-v", "error", "-ss", at.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", video, "-frames:v", "1",
             "-vf", "crop=iw/2:ih/8:iw/4:ih*7/8,format=gray", "-f", "rawvideo", raw], 0, null, default);
        return File.ReadAllBytes(raw).Any(b => b > 120);
    }

    [Fact]
    public async Task Interlaced_dvd_is_detected()
    {
        var disc = await Scanner.ScanAsync(fx.At("dvd"));
        Assert.True((await new MediaProber(fx.Paths.Ffprobe).ProbeAsync(disc.Titles[1].Source)).Video!.Interlaced);
    }

    [Fact]
    public async Task Disc_preview_renders()
    {
        var disc = await Scanner.ScanAsync(fx.At("dvd"));
        var info = await new MediaProber(fx.Paths.Ffprobe).ProbeAsync(disc.Titles[0].Source);
        var png = fx.At("preview.png");
        await new VideoConverter(fx.Paths.Ffmpeg).RenderPreviewAsync(fx.At("x.disc"), info, Options("mp4") with { BurnIn = BurnIn.First }, X264, 7, png);
        Assert.True(new FileInfo(png).Length > 1000);
    }

    [Fact]
    public async Task Sound_of_a_dvd_title_can_be_extracted()
    {
        var disc = await Scanner.ScanAsync(fx.At("dvd.iso"));
        var info = await new MediaProber(fx.Paths.Ffprobe).ProbeAsync(disc.Titles[0].Source);
        var output = fx.At("sound.mp3");
        await new AudioConverter(fx.Paths.Ffmpeg).ConvertAsync(fx.At("x.disc"), output, info, new ConversionOptions { Format = FormatCatalog.Get("mp3") });
        Assert.InRange((await new MediaProber(fx.Paths.Ffprobe).ProbeAsync(output)).Duration!.Value.TotalSeconds, 11, 12.6);
    }

    [Fact]
    public async Task Copy_protected_dvd_is_refused()
    {
        var copy = fx.CopyOf("dvd");
        var vob = Path.Combine(copy, "VIDEO_TS", "VTS_01_1.VOB");
        var data = File.ReadAllBytes(vob);
        for (var i = 0; i + 2048 <= data.Length; i += 2048)
            if (data[i + 17] is >= 0xC0 and <= 0xEF) data[i + 20] |= 0x10;
        File.WriteAllBytes(vob, data);
        var ex = await Assert.ThrowsAsync<DiscException>(() => Scanner.ScanAsync(copy));
        Assert.Contains("copy-protected", ex.Message);
    }

    [Fact]
    public async Task Copy_protected_bluray_is_refused()
    {
        var copy = fx.CopyOf("bluray");
        Directory.CreateDirectory(Path.Combine(copy, "AACS"));
        var ex = await Assert.ThrowsAsync<DiscException>(() => Scanner.ScanAsync(copy));
        Assert.Contains("copy-protected", ex.Message);
    }

    [Fact]
    public async Task Damaged_dvd_is_explained()
    {
        var copy = fx.CopyOf("dvd");
        File.WriteAllBytes(Path.Combine(copy, "VIDEO_TS", "VIDEO_TS.IFO"), new byte[10]);
        await Assert.ThrowsAsync<DiscException>(() => Scanner.ScanAsync(copy));
    }

    [Theory]
    [InlineData("bluray", 2)]
    [InlineData("bluray.iso", 1)]
    public async Task Bluray_converts_with_languages_and_chapters(string path, int titles)
    {
        if (!fx.HasOwnFfmpeg) return;
        var disc = await Scanner.ScanAsync(fx.At(path));
        Assert.Equal(titles, disc.Titles.Count);
        var main = disc.Titles.Single(t => t.IsMain);
        Assert.InRange(main.Duration.TotalSeconds, 14, 16);

        var (result, _) = await ConvertAsync(main, Options("mkv"));
        Assert.Equal(540, result.Video!.DisplayHeight);
        Assert.Equal(["ac3", "flac"], result.AudioTracks.Select(a => a.Codec));
        Assert.Equal(["eng", "jpn"], result.AudioTracks.Select(a => a.Language));
        Assert.Equal("eng", Assert.Single(result.SubtitleTracks).Language);
        Assert.Equal(3, result.ChapterCount);
    }

    [Fact]
    public async Task Bluray_trims_and_keeps_the_right_chapters()
    {
        if (!fx.HasOwnFfmpeg) return;
        var disc = await Scanner.ScanAsync(fx.At("bluray"));
        var (result, _) = await ConvertAsync(disc.Titles.Single(t => t.IsMain),
            Options("mp4") with { Start = TimeSpan.FromSeconds(6), End = TimeSpan.FromSeconds(12), BurnIn = BurnIn.First });
        Assert.Equal(2, result.ChapterCount);
        Assert.InRange(result.Duration!.Value.TotalSeconds, 5.5, 6.8);
    }

    [Theory]
    [InlineData(DiscKind.Dvd, @"E:\", @"\\.\E:")]
    [InlineData(DiscKind.Dvd, @"C:\Movies\Trip", @"C:\Movies\Trip")]
    [InlineData(DiscKind.BluRay, @"E:\", @"bluray:E:\")]
    public void Drives_are_opened_the_way_ffmpeg_needs(DiscKind kind, string path, string expected) =>
        Assert.Equal(expected, new DiscSource { Kind = kind, Path = path, Title = 1 }.InputArguments()[^1]);

    [Theory]
    [InlineData("MY_HOME_MOVIE", "My Home Movie")]
    [InlineData("Holiday 2009", "Holiday 2009")]
    [InlineData("VACATION", "Vacation")]
    public void Volume_labels_become_readable_names(string label, string expected) => Assert.Equal(expected, DiscScanner.Prettify(label));

    private (int Exit, string Out, string Err) Cli(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "winconvert-cli.exe"))
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = fx.Dir, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["WINCONVERT_FFMPEG"] = Path.GetDirectoryName(fx.Paths.Ffmpeg);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(120_000), "winconvert-cli timed out");
        return (p.ExitCode, stdout.Result, stderr.Result);
    }

    [Fact]
    public void Cli_lists_and_converts_chosen_titles()
    {
        var list = Cli("disc", fx.At("dvd.iso"), "--json");
        Assert.Equal(0, list.Exit);
        Assert.Equal(2, JsonDocument.Parse(list.Out).RootElement.GetProperty("titles").GetArrayLength());

        var output = fx.At("cli");
        var all = Cli("convert", fx.At("dvd.iso"), "--titles", "all", "-f", "mp4", "-e", "cpu", "--speed", "1", "-o", output);
        Assert.True(all.Exit == 0, all.Err);
        Assert.Equal(["dvd - Title 2.mp4", "dvd.mp4"], Directory.GetFiles(output).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        var main = Cli("convert", fx.At("dvd.iso"), "-f", "mp4", "-e", "cpu", "--dry-run");
        Assert.Contains("title 1", main.Out);
        Assert.DoesNotContain("title 2", main.Out);
        Assert.Contains(fx.At("dvd.mp4"), main.Out);
    }

    [Theory]
    [InlineData("9")]
    [InlineData("x")]
    [InlineData("3-1")]
    public void Cli_rejects_bad_titles(string titles) =>
        Assert.Equal(2, Cli("convert", fx.At("dvd.iso"), "--titles", titles, "-f", "mp4", "-e", "cpu").Exit);

    [Fact]
    public void Cli_rejects_titles_without_a_disc() => Assert.Equal(2, Cli("convert", fx.At("bluray\\BDMV\\STREAM"), "--titles", "1", "-f", "mp4").Exit);
}

public sealed class AudioCdTests(DiscFixture fx) : IClassFixture<DiscFixture>
{
    private sealed class FakeCd : ICdDrive
    {
        public required byte[] Toc { get; init; }
        public byte[]? Text { get; init; }
        public HashSet<int> BadSectors { get; init; } = [];
        public int FailuresBeforeSuccess { get; set; }
        public int ErrorCode { get; init; } = 23;

        public byte[] ReadToc() => Toc;
        public byte[]? ReadCdText() => Text;

        public void ReadAudio(int sector, int count, byte[] buffer)
        {
            if (FailuresBeforeSuccess-- > 0 || Enumerable.Range(sector, count).Any(BadSectors.Contains))
                throw new IOException("read error", unchecked((int)0x80070000) | ErrorCode);
            for (var i = 0; i < count; i++) Sector(sector + i).CopyTo(buffer, i * CdDrive.SectorSize);
        }

        public void Dispose() { }
    }

    private static byte[] Sector(int number)
    {
        var data = new byte[CdDrive.SectorSize];
        for (var i = 0; i < data.Length; i += 2)
        {
            var sample = (short)(8000 * Math.Sin(2 * Math.PI * 441 * (number * 588L + i / 4) / 44100));
            data[i] = (byte)sample;
            data[i + 1] = (byte)(sample >> 8);
        }
        return data;
    }

    private static byte[] Toc(params (int Number, int Sector, bool Data)[] entries)
    {
        var toc = new byte[804];
        toc[2] = 1;
        toc[3] = (byte)(entries.Length - 1);
        for (var i = 0; i < entries.Length; i++)
        {
            var (number, sector, data) = entries[i];
            var at = 4 + i * 8;
            var frames = sector + 150;
            toc[at + 1] = (byte)(0x10 | (data ? 4 : 0));
            toc[at + 2] = (byte)number;
            toc[at + 5] = (byte)(frames / 75 / 60);
            toc[at + 6] = (byte)(frames / 75 % 60);
            toc[at + 7] = (byte)(frames % 75);
        }
        return toc;
    }

    private static byte[] CdText(params (byte Type, string[] Values)[] blocks)
    {
        var packs = new List<byte>();
        var sequence = 0;
        foreach (var (type, values) in blocks)
        {
            var bytes = new List<(byte Value, int Track)>();
            for (var t = 0; t < values.Length; t++)
                bytes.AddRange(Encoding.Latin1.GetBytes(values[t] + "\0").Select(b => (b, t)));
            foreach (var chunk in bytes.Chunk(12))
            {
                var pack = new byte[18];
                pack[0] = type;
                pack[1] = (byte)chunk[0].Track;
                pack[2] = (byte)sequence++;
                for (var i = 0; i < chunk.Length; i++) pack[4 + i] = chunk[i].Value;
                ushort crc = 0;
                foreach (var b in pack[..16])
                {
                    crc ^= (ushort)(b << 8);
                    for (var bit = 0; bit < 8; bit++) crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
                }
                crc = (ushort)~crc;
                pack[16] = (byte)(crc >> 8);
                pack[17] = (byte)crc;
                packs.AddRange(pack);
            }
        }
        return [(byte)((packs.Count + 2) >> 8), (byte)(packs.Count + 2), 0, 0, .. packs];
    }

    private static readonly byte[] TwoTracks = Toc((1, 0, false), (2, 150, false), (0xAA, 375, false));

    [Fact]
    public void Track_list_is_read()
    {
        var tracks = CdScanner.ParseToc(TwoTracks);
        Assert.Equal([new CdTrack(1, 0, 150), new CdTrack(2, 150, 225)], tracks);
        Assert.Equal(3, tracks[1].Duration.TotalSeconds);
    }

    [Fact]
    public void Data_tracks_are_left_out()
    {
        var extra = CdScanner.ParseToc(Toc((1, 0, false), (2, 20000, false), (3, 60000, true), (0xAA, 90000, true)));
        Assert.Equal([new CdTrack(1, 0, 20000), new CdTrack(2, 20000, 28600)], extra);
        var mixed = CdScanner.ParseToc(Toc((1, 0, true), (2, 20000, false), (0xAA, 30000, false)));
        Assert.Equal([new CdTrack(2, 20000, 10000)], mixed);
    }

    [Fact]
    public void Cd_text_names_albums_and_tracks()
    {
        using var cd = new FakeCd { Toc = TwoTracks, Text = CdText((0x80, ["Café del Mar Volume 1", "A rather long first title", "Ünd"]), (0x81, ["Some Artist", "\t", "Guest"])) };
        var disc = CdScanner.Scan(cd, @"E:\");
        Assert.Equal("Café del Mar Volume 1", disc.Name);
        Assert.Equal("Some Artist", disc.Artist);
        Assert.Equal(["A rather long first title", "Ünd"], disc.Titles.Select(t => t.Name));
        Assert.Equal(["Some Artist", "Guest"], disc.Titles.Select(t => t.Artist));
        Assert.Equal(@"C:\Music\Some Artist - Café del Mar Volume 1\01 A rather long first title.disc", disc.VirtualPath(disc.Titles[0], @"C:\Music"));
        var tags = disc.KnownInfo(disc.Titles[1])!.Tags;
        Assert.Equal(("Ünd", "Guest", "Some Artist", "2/2"), (tags["title"], tags["artist"], tags["album_artist"], tags["track"]));
    }

    [Fact]
    public void Unnamed_cds_get_plain_names()
    {
        using var cd = new FakeCd { Toc = TwoTracks };
        var disc = CdScanner.Scan(cd, @"E:\");
        Assert.Equal(@"C:\Music\Audio CD\Track 02.disc", disc.VirtualPath(disc.Titles[1], @"C:\Music"));
        var renamed = disc.Rename("Album: One", "", new Dictionary<int, string> { [2] = "What?" });
        Assert.Equal(@"C:\Music\Album_ One\02 What_.disc", renamed.VirtualPath(renamed.Titles[1], @"C:\Music"));
    }

    private async Task<(string Output, string? Note)> RipAsync(FakeCd cd, string format = "flac", FakeCd? later = null)
    {
        var disc = CdScanner.Scan(cd, @"E:\").Rename("My Album", "Me", new Dictionary<int, string> { [2] = "Song" });
        var track = disc.Titles[1];
        var output = fx.At($"{Guid.NewGuid():N}.{format}");
        var converter = new AudioConverter(fx.Paths.Ffmpeg) { OpenCd = _ => later ?? cd };
        var note = await converter.ConvertAsync(fx.At("x.disc"), output, disc.KnownInfo(track)!, new ConversionOptions { Format = FormatCatalog.Get(format) });
        return (output, note);
    }

    [Fact]
    public async Task Track_is_copied_bit_for_bit_with_tags()
    {
        var (output, note) = await RipAsync(new FakeCd { Toc = TwoTracks, FailuresBeforeSuccess = 2 });
        Assert.Null(note);
        var info = await new MediaProber(fx.Paths.Ffprobe).ProbeAsync(output);
        Assert.Equal(("Song", "Me", "My Album"), (info.Tags["title"], info.Tags["artist"], info.Tags["album"]));

        var raw = fx.At($"{Guid.NewGuid():N}.raw");
        await FfmpegRunner.RunAsync(fx.Paths.Ffmpeg, ["-v", "error", "-i", output, "-f", "s16le", raw], 0, null, default);
        Assert.Equal(Enumerable.Range(150, 225).SelectMany(Sector), File.ReadAllBytes(raw));
    }

    [Fact]
    public async Task Unreadable_sectors_are_reported()
    {
        var (output, note) = await RipAsync(new FakeCd { Toc = TwoTracks, BadSectors = [200, 201, 202] });
        Assert.Contains("0.04 seconds", note);
        Assert.Equal(3, (await new MediaProber(fx.Paths.Ffprobe).ProbeAsync(output)).Duration!.Value.TotalSeconds, 2);
    }

    [Fact]
    public async Task Ruined_track_swapped_disc_and_removed_disc_fail_clearly()
    {
        var ruined = await Assert.ThrowsAsync<DiscException>(() => RipAsync(new FakeCd { Toc = TwoTracks, BadSectors = [.. Enumerable.Range(200, 100)] }));
        Assert.Contains("damaged", ruined.Message);
        var swapped = await Assert.ThrowsAsync<DiscException>(() => RipAsync(new FakeCd { Toc = TwoTracks }, later: new FakeCd { Toc = Toc((1, 0, false), (0xAA, 999, false)) }));
        Assert.Contains("back in drive E:", swapped.Message);
        var removed = await Assert.ThrowsAsync<DiscException>(() => RipAsync(new FakeCd { Toc = TwoTracks, BadSectors = [200], ErrorCode = 1112 }));
        Assert.Contains("taken out", removed.Message);
    }

    [Fact]
    public void Disc_without_audio_is_explained()
    {
        using var cd = new FakeCd { Toc = Toc((1, 0, true), (0xAA, 30000, true)) };
        Assert.Throws<DiscException>(() => CdScanner.Scan(cd, @"E:\"));
    }
}
