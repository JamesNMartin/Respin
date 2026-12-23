using System.Globalization;

namespace WinConvert.Core.Discs;

public sealed record DiscDrive(string Path, string Label)
{
    public override string ToString() => Label;
}

public sealed record DiscLocation(DiscKind Kind, string Path);

public sealed class DiscScanner(string ffmpegPath)
{
    private static readonly string[] ImageExtensions = [".iso", ".img", ".udf"];

    public Func<string, ICdDrive> OpenCd { get; init; } = path => new CdDrive(path);

    public static IReadOnlyList<DiscDrive> Drives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom).Select(d =>
        {
            var letter = d.Name.TrimEnd('\\');
            try { return new DiscDrive(d.Name, d.IsReady ? $"{letter} {Blank(d.VolumeLabel) ?? "Disc"}" : $"{letter} (no disc)"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new DiscDrive(d.Name, $"{letter} (no disc)"); }
        }).ToList();

    public static bool IsDiscImage(string path) =>
        ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static DiscLocation? Locate(string path)
    {
        try
        {
            var full = Path.GetFullPath(path.Length == 2 && path[1] == ':' ? path + "\\" : path);
            if (Directory.Exists(full))
            {
                var folder = full.Length > 3 ? Path.TrimEndingDirectorySeparator(full) : full;
                if (File.Exists(Path.Combine(folder, "VIDEO_TS", "VIDEO_TS.IFO"))) return new(DiscKind.Dvd, folder);
                if (File.Exists(Path.Combine(folder, "VIDEO_TS.IFO"))) return new(DiscKind.Dvd, folder);
                if (Directory.Exists(Path.Combine(folder, "BDMV", "PLAYLIST"))) return new(DiscKind.BluRay, folder);
                if (Path.GetFileName(folder).Equals("BDMV", StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(folder, "PLAYLIST")))
                    return new(DiscKind.BluRay, Path.GetDirectoryName(folder)!);
                if (full.Length <= 3 && DiscAccess.IsOpticalDrive(full) && Directory.EnumerateFiles(full, "*.cda").Any())
                    return new(DiscKind.AudioCd, full);
                return null;
            }
            if (!File.Exists(full)) return null;
            if (Path.GetFileName(full).ToUpperInvariant() is "VIDEO_TS.IFO" or "INDEX.BDMV") return Locate(Path.GetDirectoryName(full)!);
            if (!IsDiscImage(full)) return null;
            using (var iso = IsoFiles.TryOpen(full))
                if (iso?.Exists(@"VIDEO_TS\VIDEO_TS.IFO") == true) return new(DiscKind.Dvd, full);
            return IsoFiles.HasUdf(full) ? new(DiscKind.BluRay, full) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public async Task<DiscInfo> ScanAsync(string path, CancellationToken ct = default)
    {
        var location = await Task.Run(() => Locate(path), ct).ConfigureAwait(false);
        if (location is null && (IsDriveRoot(path) && DiscAccess.IsOpticalDrive(path)))
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path + (path.EndsWith('\\') ? "" : "\\")))!;
            location = new DiscLocation(DiscKind.AudioCd, root);
        }
        if (location is null)
            throw new DiscException(IsDiscImage(path)
                ? "This disc image doesn't hold a DVD or Blu-ray movie."
                : "There's no DVD or Blu-ray movie here. Choose the disc's folder (the one that has VIDEO_TS or BDMV in it) or an ISO file.");
        return await ScanAsync(location, ct).ConfigureAwait(false);
    }

    public async Task<DiscInfo> ScanAsync(DiscLocation location, CancellationToken ct = default)
    {
        using var access = await DiscAccess.EnterAsync(
            new DiscSource { Kind = location.Kind, Path = location.Path, Title = 0 }, ct).ConfigureAwait(false);
        try
        {
            return location.Kind switch
            {
                DiscKind.AudioCd => await Task.Run(() =>
                {
                    using var drive = OpenCd(location.Path);
                    return CdScanner.Scan(drive, location.Path);
                }, ct).ConfigureAwait(false),
                DiscKind.Dvd => await Task.Run(() => ScanDvd(location.Path), ct).ConfigureAwait(false),
                _ => await ScanBluRayAsync(location.Path, ct).ConfigureAwait(false),
            };
        }
        catch (IOException ex) when (location.Kind == DiscKind.AudioCd)
        {
            throw new DiscException($"There's no disc that can be read in drive {location.Path.TrimEnd('\\')} ({ex.Message.TrimEnd('.')}).");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new DiscException($"Couldn't read this {DiscInfo.KindText(location.Kind)}. It may be damaged or copy-protected ({ex.Message.TrimEnd('.')}).");
        }
    }

    private static DiscInfo ScanDvd(string path)
    {
        using IDiscFiles files = File.Exists(path) ? IsoFiles.TryOpen(path)! : new FolderFiles(path);
        var folder = files.Exists("VIDEO_TS.IFO") ? "" : "VIDEO_TS\\";
        var titles = DvdScanner.ReadTitles(files, folder);
        if (titles.Count == 0) throw new DiscException("This DVD has no titles that can be played.");
        var main = titles.MaxBy(t => t.Duration)!;
        if (DvdScanner.IsCopyProtected(files, folder, main.TitleSet)) throw Protected(DiscKind.Dvd);
        var name = DiscName(path);
        var id = DiscAccess.VolumeId(path);
        return new DiscInfo
        {
            Kind = DiscKind.Dvd,
            Path = path,
            Name = name,
            Titles = titles.Select(t => new DiscTitle
            {
                Number = t.Number,
                Name = $"Title {t.Number}",
                Duration = t.Duration,
                ChapterCount = t.Chapters,
                AngleCount = Math.Max(1, t.Angles),
                IsMain = t == main,
                Source = new DiscSource { Kind = DiscKind.Dvd, Path = path, Title = t.Number, DiscId = id, DiscName = name },
            }).ToList(),
        };
    }

    private async Task<DiscInfo> ScanBluRayAsync(string path, CancellationToken ct)
    {
        if (Directory.Exists(Path.Combine(path, "AACS"))) throw Protected(DiscKind.BluRay);
        var playlists = await BluRayScanner.ReadPlaylistsAsync(path, ffmpegPath, ct).ConfigureAwait(false);
        if (playlists.Count == 0)
            throw new DiscException(File.Exists(path)
                ? "This disc image doesn't hold a DVD or Blu-ray movie that can be read."
                : "This Blu-ray has no titles that can be played.");
        var longest = playlists.MaxBy(p => p.Duration);
        var name = DiscName(path);
        var id = DiscAccess.VolumeId(path);
        return new DiscInfo
        {
            Kind = DiscKind.BluRay,
            Path = path,
            Name = name,
            Titles = playlists.Select((p, i) => new DiscTitle
            {
                Number = i + 1,
                Name = $"Title {i + 1}",
                Duration = p.Duration,
                IsMain = p == longest,
                Source = new DiscSource { Kind = DiscKind.BluRay, Path = path, Title = p.Playlist, DiscId = id, DiscName = name },
            }).ToList(),
        };
    }

    public static DiscException Protected(DiscKind kind) => new(
        $"This {DiscInfo.KindText(kind)} is copy-protected, so WinConvert can't read it. Most movies sold in shops are. " +
        "Home movies and discs without copy protection work.");

    public static string DiscName(string path)
    {
        string? name = null;
        if (path.Length <= 3)
        {
            try { name = new DriveInfo(path).VolumeLabel; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        else
        {
            name = File.Exists(path) ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
            if (name.Equals("VIDEO_TS", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileName(Path.GetDirectoryName(path));
        }
        return Blank(Prettify(name)) ?? "Disc";
    }

    public static string? Prettify(string? label)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Any(char.IsLower) || !label.Contains('_') && label.Length <= 4) return label?.Trim();
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(label.Replace('_', ' ').Trim().ToLowerInvariant());
    }

    public static string DefaultFolder(DiscInfo disc)
    {
        if (disc.Kind != DiscKind.AudioCd && !DiscAccess.IsOpticalDrive(disc.Path))
            return Path.GetDirectoryName(Path.GetFileName(disc.Path).Equals("VIDEO_TS", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(disc.Path)! : disc.Path) ?? disc.Path;
        return Environment.GetFolderPath(disc.Kind == DiscKind.AudioCd ? Environment.SpecialFolder.MyMusic : Environment.SpecialFolder.MyVideos);
    }

    private static bool IsDriveRoot(string path) => path.Length is 2 or 3 && path[1] == ':';

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
