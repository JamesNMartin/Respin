namespace WinConvert.Core.Discs;

public static class CdRipper
{
    private const int ChunkSectors = 26;
    private const int ChunkAttempts = 3;
    private const int SectorAttempts = 5;
    private const int MaxBadInARow = 75;
    private static readonly int[] DiscGoneErrors = [21, 55, 433, 1110, 1112, 1167];

    public static async Task<int> RipAsync(
        Func<string, ICdDrive> open, DiscSource source, string wavPath, IProgress<double>? progress, CancellationToken ct)
    {
        using var access = await DiscAccess.EnterAsync(source, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            ICdDrive drive;
            try { drive = open(source.Path); }
            catch (IOException) { throw DiscAccess.WrongDisc(source); }
            using (drive)
            {
                byte[] toc;
                try { toc = drive.ReadToc(); }
                catch (IOException) { throw DiscAccess.WrongDisc(source); }
                if (CdScanner.DiscId(toc) != source.DiscId) throw DiscAccess.WrongDisc(source);
                using var output = new FileStream(wavPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
                return Rip(drive, source.Track!, output, progress, ct);
            }
        }, ct).ConfigureAwait(false);
    }

    public static int Rip(ICdDrive drive, CdTrack track, Stream output, IProgress<double>? progress, CancellationToken ct)
    {
        WriteHeader(output, (long)track.SectorCount * CdDrive.SectorSize);
        var buffer = new byte[ChunkSectors * CdDrive.SectorSize];
        var single = new byte[CdDrive.SectorSize];
        var bad = 0;
        var badInARow = 0;
        for (var done = 0; done < track.SectorCount;)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(ChunkSectors, track.SectorCount - done);
            if (TryRead(drive, track.StartSector + done, count, buffer, ChunkAttempts))
            {
                badInARow = 0;
            }
            else
            {
                for (var i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (TryRead(drive, track.StartSector + done + i, 1, single, SectorAttempts))
                    {
                        badInARow = 0;
                    }
                    else
                    {
                        Array.Clear(single);
                        bad++;
                        if (++badInARow >= MaxBadInARow)
                            throw new DiscException("This track is too damaged to read. Try cleaning the disc.");
                    }
                    single.CopyTo(buffer, i * CdDrive.SectorSize);
                }
            }
            output.Write(buffer, 0, count * CdDrive.SectorSize);
            done += count;
            progress?.Report((double)done / track.SectorCount);
        }
        return bad;
    }

    public static string? DescribeDamage(int badSectors) => badSectors == 0
        ? null
        : $"Couldn't read {badSectors / (double)CdTrack.SectorsPerSecond:0.00} seconds of this track, so there may be a click or gap. Try cleaning the disc.";

    private static bool TryRead(ICdDrive drive, int sector, int count, byte[] buffer, int attempts)
    {
        for (var i = 0; i < attempts; i++)
        {
            try
            {
                drive.ReadAudio(sector, count, buffer);
                return true;
            }
            catch (IOException ex)
            {
                if (DiscGoneErrors.Contains(ex.HResult & 0xFFFF)) throw new DiscException("The disc was taken out before the track finished.");
            }
        }
        return false;
    }

    private static void WriteHeader(Stream output, long dataSize)
    {
        using var w = new BinaryWriter(output, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8);
        w.Write((uint)(36 + dataSize));
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)2);
        w.Write(44100);
        w.Write(44100 * 4);
        w.Write((short)4);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write((uint)dataSize);
    }
}
