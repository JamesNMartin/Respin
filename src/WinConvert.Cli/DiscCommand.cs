using System.Globalization;
using WinConvert.Core;
using WinConvert.Core.Discs;

namespace WinConvert.Cli;

internal static class DiscCommand
{
    public static bool IsDisc(string path) =>
        DiscScanner.IsDiscImage(path) || (path.TrimEnd('\\', '/').Length == 2 && DiscAccess.IsOpticalDrive(path)) || DiscScanner.Locate(path) is not null;

    public static async Task<int> RunAsync(ParsedArgs a)
    {
        a.MaxPositionals(1);
        var json = a.Has("json");
        if (a.Positionals.Count == 0)
        {
            var drives = DiscScanner.Drives();
            if (json) Program.WriteJson(drives.Select(d => new { d.Path, d.Label }));
            else if (drives.Count == 0) Console.WriteLine("This PC has no CD, DVD or Blu-ray drive. Give an ISO file or a folder copied from a disc.");
            else foreach (var d in drives) Console.WriteLine(d.Label);
            return ExitCodes.Ok;
        }
        var path = a.Positionals[0];
        if (!File.Exists(path) && !Directory.Exists(path) && !DiscAccess.IsOpticalDrive(path)) throw new UsageException($"\"{path}\" doesn't exist.");
        var engine = Program.RequireEngine();
        DiscInfo disc;
        try { disc = await new DiscScanner(engine.Ffmpeg).ScanAsync(path); }
        catch (DiscException ex)
        {
            if (json) Program.WriteJson(new { Path = path, Error = ex.Message });
            else Console.Error.WriteLine($"winconvert-cli: {ex.Message}");
            return ExitCodes.SomeFailed;
        }
        if (json)
        {
            Program.WriteJson(new
            {
                disc.Path,
                Kind = disc.KindName,
                disc.Name,
                disc.Artist,
                Titles = disc.Titles.Select(t => new
                {
                    t.Number, t.Name, t.Artist, DurationSeconds = t.Duration.TotalSeconds,
                    Chapters = t.ChapterCount > 0 ? t.ChapterCount : (int?)null, Main = t.IsMain ? true : (bool?)null,
                }),
            });
            return ExitCodes.Ok;
        }
        Console.WriteLine($"{disc.KindName}: {(disc.Artist is null ? "" : disc.Artist + " - ")}{disc.Name}");
        foreach (var t in disc.Titles) Console.WriteLine($"  {t.Number,3}  {t.Name}  ({t.Describe()})");
        return ExitCodes.Ok;
    }

    public static IReadOnlyList<DiscTitle> Choose(DiscInfo disc, string? titles)
    {
        var wanted = titles?.Trim().ToLowerInvariant() ?? (disc.Kind == DiscKind.AudioCd ? "all" : "main");
        if (wanted == "all") return disc.Titles;
        if (wanted == "main") return [disc.Titles.FirstOrDefault(t => t.IsMain) ?? disc.Titles.MaxBy(t => t.Duration)!];
        var numbers = new List<int>();
        foreach (var part in wanted.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Split('-');
            if (ends.Length > 2 || !Number(ends[0], out var from) || !Number(ends[^1], out var to) || to < from || to > 999)
                throw new UsageException($"--titles must be main, all, or numbers such as 1,3 or 2-5, not \"{titles}\".");
            numbers.AddRange(Enumerable.Range(from, to - from + 1));
        }
        if (numbers.Count == 0) throw new UsageException("--titles needs at least one number.");
        return numbers.Distinct().Select(n => disc.Titles.FirstOrDefault(t => t.Number == n)
            ?? throw new UsageException($"This {disc.KindName} has no title {n}. Run \"winconvert-cli disc\" with its path to list them.")).ToList();
    }

    private static bool Number(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
}
