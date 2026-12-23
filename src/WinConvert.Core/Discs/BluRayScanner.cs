using System.Globalization;
using System.Text.RegularExpressions;
using WinConvert.Core.Video;

namespace WinConvert.Core.Discs;

public sealed record BluRayDetails(IReadOnlyDictionary<int, string> Languages, IReadOnlyList<TimeSpan> Chapters);

internal static partial class BluRayScanner
{
    public static async Task<IReadOnlyList<(int Playlist, TimeSpan Duration)>> ReadPlaylistsAsync(string path, string ffmpegPath, CancellationToken ct)
    {
        var result = await FfmpegRunner.RunAsync(
            ffmpegPath, ["-hide_banner", "-nostdin", "-loglevel", "info", "-i", "bluray:" + path], 0, null, ct, captureStderrLines: true).ConfigureAwait(false);
        var log = string.Join('\n', result.Output);
        if (IsProtected(log)) throw DiscScanner.Protected(DiscKind.BluRay);
        return PlaylistPattern().Matches(log)
            .Select(m => (Number(m, 1), new TimeSpan(Number(m, 2), Number(m, 3), Number(m, 4))))
            .DistinctBy(p => p.Item1)
            .ToList();
    }

    public static bool IsProtected(string log) =>
        log.Contains("encrypted with AACS", StringComparison.Ordinal) ||
        log.Contains("can't decrypt this media", StringComparison.Ordinal) ||
        log.Contains("BD+ encrypted", StringComparison.Ordinal);

    public static BluRayDetails ParseDetails(string log)
    {
        var languages = new Dictionary<int, string>();
        foreach (Match m in LanguagePattern().Matches(log))
            languages.TryAdd(int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture), m.Groups[2].Value);
        var chapters = ChapterPattern().Matches(log)
            .Select(m => TimeSpan.FromSeconds(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 90000.0))
            .Distinct()
            .Order()
            .ToList();
        return new BluRayDetails(languages, chapters);
    }

    private static int Number(Match m, int group) => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"playlist (\d{5})\.mpls \((\d+):(\d\d):(\d\d)\)")]
    private static partial Regex PlaylistPattern();

    [GeneratedRegex(@"stream 0x([0-9a-f]{4}) language ([a-z]{3})")]
    private static partial Regex LanguagePattern();

    [GeneratedRegex(@"chapter start (\d+)")]
    private static partial Regex ChapterPattern();
}
