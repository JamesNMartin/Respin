using System.Globalization;
using System.Text.RegularExpressions;

namespace WinConvert.Core.Nas;

public static partial class NasOrganizer
{
    public static string Help { get; } =
        "Folders are created for you. Build them from the file's tags:\n\n" +
        "{artist}   Artist\n{albumartist}   Album artist\n{album}   Album\n{year}   Year\n{genre}   Genre\n{disc}   Disc number\n" +
        "{show}   TV show, from names like Show S01E02\n{season:00}   Season number, two digits\n{name}   The file's name\n\n" +
        "Use \\ between folders. A folder whose tag is missing is left out. Leave the box empty to use the main folder.";

    public static string? Validate(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return null;
        return NamePattern.Validate(EpisodeFields().Replace(pattern, "x"));
    }

    public static string Example(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return "the main folder";
        var example = pattern.Replace('/', '\\');
        foreach (var (field, sample) in new[]
        {
            ("albumartist", "Artist"), ("artist", "Artist"), ("album", "Album"), ("year", "Year"), ("genre", "Genre"),
            ("disc", "1"), ("track", "1"), ("title", "Title"), ("show", "Show"), ("name", "Name"),
        })
            example = Regex.Replace(example, $@"\{{{field}(:0+)?\}}", sample, RegexOptions.IgnoreCase);
        return EpisodeFields().Replace(example, m => 1.ToString(m.Groups[2].Success ? m.Groups[2].Value : "0", CultureInfo.InvariantCulture)).Trim('\\');
    }

    public static string Folder(NasConnection connection, string localFile, bool isVideo, IReadOnlyDictionary<string, string>? tags)
    {
        var episode = isVideo ? Episode(localFile, tags) : null;
        var pattern = !isVideo ? connection.MusicPattern : episode is not null ? connection.ShowPattern : connection.VideoPattern;
        var folders = new List<string>();
        foreach (var part in (pattern ?? "").Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var missing = false;
            var filled = EpisodeFields().Replace(part, m =>
            {
                if (episode is null)
                {
                    missing = true;
                    return "";
                }
                var value = m.Groups[1].Value.Equals("show", StringComparison.OrdinalIgnoreCase)
                    ? episode.Value.Show
                    : episode.Value.Season.ToString(m.Groups[2].Success ? m.Groups[2].Value : "0", CultureInfo.InvariantCulture);
                return value.Replace('/', '-').Replace('\\', '-').Replace("{", "{{").Replace("}", "}}");
            });
            if (missing || NamePattern.Apply(filled, localFile, tags) is not { } folder) continue;
            folders.Add(folder.Replace('\\', '-').Replace('/', '-'));
        }
        return string.Join('/', folders);
    }

    public static string RemotePath(NasConnection connection, string localFile, bool isVideo, IReadOnlyDictionary<string, string>? tags) =>
        Combine(connection.Folder, Folder(connection, localFile, isVideo, tags), Path.GetFileName(localFile));

    public static string Combine(params string[] parts)
    {
        var rooted = parts.FirstOrDefault(p => p.Length > 0)?.StartsWith('/') == true;
        return (rooted ? "/" : "") + string.Join('/', parts.Select(p => p.Trim('/')).Where(p => p.Length > 0));
    }

    public static (string Show, int Season)? Episode(string file, IReadOnlyDictionary<string, string>? tags)
    {
        if (Tag(tags, "show") is { } show && int.TryParse(Tag(tags, "season_number"), NumberStyles.None, CultureInfo.InvariantCulture, out var season))
            return (show, season);
        var match = EpisodeName().Match(Path.GetFileNameWithoutExtension(file));
        if (!match.Success) return null;
        var name = match.Groups["show"].Value;
        if (!name.Contains(' ')) name = name.Replace('.', ' ').Replace('_', ' ');
        name = name.Trim(' ', '-', '.', '_', '(', '[');
        return name.Length == 0 ? null : (name, int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture));
    }

    private static string? Tag(IReadOnlyDictionary<string, string>? tags, string key) =>
        tags is not null && tags.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    [GeneratedRegex(@"\{(show|season)(?::(0+))?\}", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeFields();

    [GeneratedRegex(@"^(?<show>.+?)[ ._\-\[\(]+(?:s(?<season>\d{1,2})[ ._]?e\d{1,3}|(?<season>\d{1,2})x\d{2,3})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeName();
}
