using System.Collections.Concurrent;
using System.Globalization;

namespace WinConvert.Core.Discs;

public enum DiscKind { AudioCd, Dvd, BluRay }

public sealed class DiscException(string message) : Exception(message);

public sealed record CdTrack(int Number, int StartSector, int SectorCount)
{
    public const int SectorsPerSecond = 75;
    public TimeSpan Duration => TimeSpan.FromSeconds(SectorCount / (double)SectorsPerSecond);
}

public sealed record DiscSource
{
    public required DiscKind Kind { get; init; }
    public required string Path { get; init; }
    public required int Title { get; init; }
    public string DiscId { get; init; } = "";
    public string DiscName { get; init; } = "";
    public CdTrack? Track { get; init; }
    public IReadOnlyList<TimeSpan> Chapters { get; init; } = [];

    private string DevicePath => Path.Length is 2 or 3 && Path[1] == ':' ? $@"\\.\{Path[0]}:" : Path;

    public IReadOnlyList<string> InputArguments() => Kind switch
    {
        DiscKind.Dvd => ["-f", "dvdvideo", "-title", Title.ToString(CultureInfo.InvariantCulture), "-i", DevicePath],
        DiscKind.BluRay => ["-playlist", Title.ToString(CultureInfo.InvariantCulture), "-i", "bluray:" + Path],
        _ => throw new InvalidOperationException("Audio CD tracks are read by CdRipper."),
    };
}

public sealed record DiscTitle
{
    public required int Number { get; init; }
    public required string Name { get; init; }
    public required TimeSpan Duration { get; init; }
    public required DiscSource Source { get; init; }
    public int ChapterCount { get; init; }
    public int AngleCount { get; init; } = 1;
    public bool IsMain { get; init; }
    public string? Artist { get; init; }

    public string Describe()
    {
        var parts = new List<string> { Duration.TotalHours >= 1 ? Duration.ToString(@"h\:mm\:ss") : Duration.ToString(@"m\:ss") };
        if (ChapterCount > 1) parts.Add($"{ChapterCount} chapters");
        if (AngleCount > 1) parts.Add($"{AngleCount} angles");
        if (IsMain) parts.Add("longest");
        return string.Join(" · ", parts);
    }
}

public sealed record DiscInfo
{
    public required DiscKind Kind { get; init; }
    public required string Path { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<DiscTitle> Titles { get; init; }
    public string? Artist { get; init; }

    public string KindName => KindText(Kind);

    public static string KindText(DiscKind kind) => kind switch
    {
        DiscKind.AudioCd => "Audio CD",
        DiscKind.Dvd => "DVD",
        _ => "Blu-ray",
    };

    public DiscInfo Rename(string name, string? artist, IReadOnlyDictionary<int, string>? titles = null) => this with
    {
        Name = name.Trim(),
        Artist = string.IsNullOrWhiteSpace(artist) ? null : artist.Trim(),
        Titles = Titles.Select(t => t with
        {
            Name = titles is not null && titles.TryGetValue(t.Number, out var n) && !string.IsNullOrWhiteSpace(n) ? n.Trim() : t.Name,
        }).ToList(),
    };

    public string FolderName => Kind == DiscKind.AudioCd ? NamePattern.Clean(Artist is null ? Name : $"{Artist} - {Name}") : "";

    public string VirtualPath(DiscTitle title, string baseFolder)
    {
        if (Kind == DiscKind.AudioCd)
        {
            var isGeneric = title.Name == CdScanner.DefaultTrackName(title.Number);
            var name = isGeneric ? title.Name : $"{title.Number:00} {title.Name}";
            return System.IO.Path.Combine(baseFolder, FolderName, NamePattern.Clean(name) + ".disc");
        }
        var file = title.IsMain ? Name : $"{Name} - {title.Name}";
        return System.IO.Path.Combine(baseFolder, NamePattern.Clean(file) + ".disc");
    }

    public MediaInfo? KnownInfo(DiscTitle title)
    {
        if (Kind != DiscKind.AudioCd) return null;
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = title.Name,
            ["track"] = $"{title.Number}/{Titles.Max(t => t.Number)}",
        };
        if (Name != CdScanner.DefaultAlbumName) tags["album"] = Name;
        if ((title.Artist ?? Artist) is { } artist) tags["artist"] = artist;
        if (Artist is not null) tags["album_artist"] = Artist;
        return new MediaInfo
        {
            ContainerName = "cdda",
            Codec = "pcm_s16le",
            SampleFormat = "s16",
            SampleRate = 44100,
            Channels = 2,
            BitsPerSample = 16,
            AudioBitRate = 1411200,
            AudioStreamIndex = 0,
            Duration = title.Duration,
            Tags = tags,
            Disc = title.Source,
        };
    }
}

public static class DiscAccess
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsOpticalDrive(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        if (root is not { Length: 3 } || root[1] != ':') return false;
        try { return new DriveInfo(root).DriveType == DriveType.CDRom; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    public static async Task<IDisposable?> EnterAsync(DiscSource? source, CancellationToken ct)
    {
        if (source is null || (source.Kind != DiscKind.AudioCd && !IsOpticalDrive(source.Path))) return null;
        var gate = Gates.GetOrAdd(Path.GetPathRoot(Path.GetFullPath(source.Path)) ?? source.Path, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(gate);
    }

    public static string VolumeId(string path)
    {
        if (!IsOpticalDrive(path)) return "";
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
            return $"{drive.VolumeLabel}|{drive.TotalSize.ToString(CultureInfo.InvariantCulture)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "empty"; }
    }

    public static void EnsureSameDisc(DiscSource? source)
    {
        if (source is null || source.Kind == DiscKind.AudioCd || source.DiscId.Length == 0) return;
        if (VolumeId(source.Path) != source.DiscId) throw WrongDisc(source);
    }

    public static DiscException WrongDisc(DiscSource source) =>
        new($"Put the disc \"{source.DiscName}\" back in drive {Path.GetPathRoot(source.Path)?.TrimEnd('\\')} and try again.");

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) gate.Release();
        }
    }
}
