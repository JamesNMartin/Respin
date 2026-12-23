using System.Security.Cryptography;
using System.Text;

namespace WinConvert.Core.Discs;

public sealed record CdTextInfo(IReadOnlyDictionary<int, string> Titles, IReadOnlyDictionary<int, string> Performers);

public static class CdScanner
{
    public const string DefaultAlbumName = "Audio CD";
    private const int LeadOutTrack = 0xAA;
    private const int SessionGapSectors = 11400;

    public static string DefaultTrackName(int number) => $"Track {number:00}";

    public static string DiscId(byte[] toc) => Convert.ToHexString(SHA256.HashData(toc))[..16];

    public static IReadOnlyList<CdTrack> ParseToc(byte[] toc)
    {
        var entries = new List<(int Number, int Sector, bool IsData)>();
        for (var i = 4; i + 8 <= toc.Length; i += 8)
        {
            int number = toc[i + 2];
            if (number == 0) break;
            var sector = (toc[i + 5] * 60 + toc[i + 6]) * CdTrack.SectorsPerSecond + toc[i + 7] - 150;
            entries.Add((number, sector, (toc[i + 1] & 0x04) != 0));
            if (number == LeadOutTrack) break;
        }
        var tracks = new List<CdTrack>();
        for (var i = 0; i + 1 < entries.Count; i++)
        {
            var (number, start, isData) = entries[i];
            if (isData || number == LeadOutTrack) continue;
            var next = entries[i + 1];
            var end = next.Sector;
            if (next.IsData && next.Number != LeadOutTrack && end - start > SessionGapSectors) end -= SessionGapSectors;
            if (end > start) tracks.Add(new CdTrack(number, start, end - start));
        }
        return tracks;
    }

    public static CdTextInfo ParseCdText(byte[]? data)
    {
        var titles = new Dictionary<int, string>();
        var performers = new Dictionary<int, string>();
        if (data is not null)
        {
            Collect(data, 0x80, titles);
            Collect(data, 0x81, performers);
        }
        return new CdTextInfo(titles, performers);
    }

    private static void Collect(byte[] data, byte type, Dictionary<int, string> result)
    {
        var text = new List<byte>();
        var track = 0;
        string? previous = null;
        for (var i = 4; i + 18 <= data.Length; i += 18)
        {
            var pack = data.AsSpan(i, 18);
            if (pack[0] != type || (pack[3] & 0x70) != 0 || (pack[3] & 0x80) != 0 || !IsIntact(pack)) continue;
            if (text.Count == 0) track = pack[1] & 0x7F;
            foreach (var b in pack.Slice(4, 12))
            {
                if (b != 0)
                {
                    text.Add(b);
                    continue;
                }
                if (text.Count > 0)
                {
                    var value = Encoding.Latin1.GetString([.. text]).Trim(' ');
                    if (value == "\t") value = previous ?? "";
                    previous = value;
                    if (value.Length > 0) result.TryAdd(track, value);
                    text.Clear();
                }
                track++;
            }
        }
    }

    private static bool IsIntact(ReadOnlySpan<byte> pack)
    {
        ushort crc = 0;
        foreach (var b in pack[..16])
        {
            crc ^= (ushort)(b << 8);
            for (var bit = 0; bit < 8; bit++) crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
        }
        var stored = (ushort)((pack[16] << 8) | pack[17]);
        return stored == (ushort)~crc || stored == 0;
    }

    public static DiscInfo Scan(ICdDrive drive, string path)
    {
        var toc = drive.ReadToc();
        var tracks = ParseToc(toc);
        if (tracks.Count == 0) throw new DiscException("This disc has no audio tracks and isn't a DVD or Blu-ray movie.");
        CdTextInfo text;
        try { text = ParseCdText(drive.ReadCdText()); }
        catch (IOException) { text = ParseCdText(null); }
        var id = DiscId(toc);
        var name = text.Titles.GetValueOrDefault(0, DefaultAlbumName);
        return new DiscInfo
        {
            Kind = DiscKind.AudioCd,
            Path = path,
            Name = name,
            Artist = text.Performers.GetValueOrDefault(0),
            Titles = tracks.Select(t => new DiscTitle
            {
                Number = t.Number,
                Name = text.Titles.GetValueOrDefault(t.Number, DefaultTrackName(t.Number)),
                Artist = text.Performers.GetValueOrDefault(t.Number),
                Duration = t.Duration,
                Source = new DiscSource { Kind = DiscKind.AudioCd, Path = path, Title = t.Number, Track = t, DiscId = id, DiscName = name },
            }).ToList(),
        };
    }
}
