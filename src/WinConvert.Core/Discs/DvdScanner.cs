using System.Buffers.Binary;
using System.Text;

namespace WinConvert.Core.Discs;

internal sealed record DvdTitle(int Number, int TitleSet, int Angles, int Chapters, TimeSpan Duration);

internal static class DvdScanner
{
    private const int SectorSize = 2048;
    private const int SampleSectors = 512;

    public static IReadOnlyList<DvdTitle> ReadTitles(IDiscFiles files, string folder)
    {
        var main = ReadIfo(files, folder + "VIDEO_TS.IFO", "DVDVIDEO-VMG");
        var table = (long)U32(main, 0xC4) * SectorSize;
        var count = U16(main, table);
        var titleSets = new Dictionary<int, byte[]?>();
        var titles = new List<DvdTitle>();
        for (var i = 0; i < Math.Min(count, 99); i++)
        {
            var entry = table + 8 + i * 12;
            int angles = U8(main, entry + 1), chapters = U16(main, entry + 2), set = U8(main, entry + 6), indexInSet = U8(main, entry + 7);
            if (!titleSets.TryGetValue(set, out var ifo))
            {
                try { ifo = ReadIfo(files, $"{folder}VTS_{set:00}_0.IFO", "DVDVIDEO-VTS"); }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { ifo = null; }
                titleSets[set] = ifo;
            }
            if (ifo is null) continue;
            var duration = TitleDuration(ifo, indexInSet);
            if (duration > TimeSpan.Zero) titles.Add(new DvdTitle(i + 1, set, angles, chapters, duration));
        }
        return titles;
    }

    public static bool IsCopyProtected(IDiscFiles files, string folder, int titleSet)
    {
        for (var part = 1; part <= 9; part++)
        {
            var vob = $"{folder}VTS_{titleSet:00}_{part}.VOB";
            if (!files.Exists(vob)) break;
            foreach (var megabytes in new[] { 0, 64, 512 })
                if (HasScrambledSector(files.Read(vob, (long)megabytes << 20, SampleSectors * SectorSize))) return true;
        }
        return false;
    }

    public static bool HasScrambledSector(byte[] data)
    {
        for (var i = 0; i + SectorSize <= data.Length; i += SectorSize)
        {
            if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1 || data[i + 3] != 0xBA) continue;
            var pes = i + 14 + (data[i + 13] & 7);
            if (data[pes] != 0 || data[pes + 1] != 0 || data[pes + 2] != 1) continue;
            var stream = data[pes + 3];
            if (stream is 0xBD or (>= 0xC0 and <= 0xEF) && (data[pes + 6] & 0x30) != 0) return true;
        }
        return false;
    }

    private static TimeSpan TitleDuration(byte[] ifo, int indexInSet)
    {
        var parts = (long)U32(ifo, 0xC8) * SectorSize;
        if (indexInSet < 1 || indexInSet > U16(ifo, parts)) return TimeSpan.Zero;
        var firstPart = parts + U32(ifo, parts + 8 + (indexInSet - 1) * 4);
        var chain = U16(ifo, firstPart);
        var chains = (long)U32(ifo, 0xCC) * SectorSize;
        if (chain < 1 || chain > U16(ifo, chains)) return TimeSpan.Zero;
        var program = chains + U32(ifo, chains + 8 + (chain - 1) * 8 + 4);
        var fraction = U8(ifo, program + 7);
        var framesPerSecond = (fraction & 0xC0) == 0x40 ? 25 : 30;
        return new TimeSpan(Bcd(U8(ifo, program + 4)), Bcd(U8(ifo, program + 5)), Bcd(U8(ifo, program + 6)))
            + TimeSpan.FromSeconds(Bcd((byte)(fraction & 0x3F)) / (double)framesPerSecond);
    }

    private static byte[] ReadIfo(IDiscFiles files, string path, string signature)
    {
        var data = files.Read(path, 0, 16 << 20);
        if (data.Length < SectorSize || Encoding.ASCII.GetString(data, 0, 12) != signature)
            throw new InvalidDataException($"{path} is damaged.");
        return data;
    }

    private static int Bcd(byte b) => (b >> 4) * 10 + (b & 15);
    private static byte U8(byte[] d, long at) => at >= 0 && at < d.Length ? d[at] : (byte)0;
    private static int U16(byte[] d, long at) => at >= 0 && at + 2 <= d.Length ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan((int)at)) : 0;
    private static uint U32(byte[] d, long at) => at >= 0 && at + 4 <= d.Length ? BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan((int)at)) : 0;
}
