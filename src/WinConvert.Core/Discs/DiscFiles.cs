using System.Buffers.Binary;
using System.Text;

namespace WinConvert.Core.Discs;

internal interface IDiscFiles : IDisposable
{
    bool Exists(string path);
    byte[] Read(string path, long offset, int count);
}

internal sealed class FolderFiles(string root) : IDiscFiles
{
    public bool Exists(string path) => File.Exists(Path.Combine(root, path));

    public byte[] Read(string path, long offset, int count)
    {
        using var stream = File.OpenRead(Path.Combine(root, path));
        if (offset >= stream.Length) return [];
        stream.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[Math.Min(count, stream.Length - offset)];
        stream.ReadExactly(buffer);
        return buffer;
    }

    public void Dispose() { }
}

internal sealed class IsoFiles : IDiscFiles
{
    private const int SectorSize = 2048;
    private readonly FileStream _iso;
    private readonly Dictionary<string, (long Offset, long Size)> _files = new(StringComparer.OrdinalIgnoreCase);

    private IsoFiles(FileStream iso) => _iso = iso;

    public static IsoFiles? TryOpen(string isoPath)
    {
        var files = new IsoFiles(File.OpenRead(isoPath));
        var descriptor = files.ReadRaw(16L * SectorSize, SectorSize);
        if (descriptor.Length < SectorSize || descriptor[0] != 1 || Encoding.ASCII.GetString(descriptor, 1, 5) != "CD001")
        {
            files.Dispose();
            return null;
        }
        files.AddFolder(descriptor.AsSpan(156), "", 0);
        return files;
    }

    public static bool HasUdf(string isoPath)
    {
        using var iso = File.OpenRead(isoPath);
        var buffer = new byte[5];
        for (var sector = 16; sector < 32; sector++)
        {
            iso.Seek((long)sector * SectorSize + 1, SeekOrigin.Begin);
            if (iso.ReadAtLeast(buffer, 5, throwOnEndOfStream: false) < 5) return false;
            if (Encoding.ASCII.GetString(buffer) is "NSR02" or "NSR03") return true;
        }
        return false;
    }

    private void AddFolder(ReadOnlySpan<byte> record, string prefix, int depth)
    {
        var data = ReadRaw(Extent(record), (int)Math.Min(Size(record), 1 << 20));
        for (var i = 0; i < data.Length;)
        {
            int length = data[i];
            if (length < 34 || i + length > data.Length)
            {
                i = (i / SectorSize + 1) * SectorSize;
                continue;
            }
            var entry = data.AsSpan(i, length);
            i += length;
            var nameLength = Math.Min(entry[32], length - 33);
            if (nameLength == 1 && entry[33] <= 1) continue;
            var name = prefix + Encoding.ASCII.GetString(entry.Slice(33, nameLength)).Split(';')[0].TrimEnd('.');
            if ((entry[25] & 0x02) != 0)
            {
                if (depth < 2) AddFolder(entry, name + "\\", depth + 1);
            }
            else
            {
                _files.TryAdd(name, (Extent(entry), Size(entry)));
            }
        }
    }

    private static long Extent(ReadOnlySpan<byte> record) => (long)BinaryPrimitives.ReadUInt32LittleEndian(record[2..]) * SectorSize;
    private static long Size(ReadOnlySpan<byte> record) => BinaryPrimitives.ReadUInt32LittleEndian(record[10..]);

    private byte[] ReadRaw(long offset, int count)
    {
        if (offset >= _iso.Length) return [];
        _iso.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[Math.Min(count, _iso.Length - offset)];
        _iso.ReadExactly(buffer);
        return buffer;
    }

    public bool Exists(string path) => _files.ContainsKey(path);

    public byte[] Read(string path, long offset, int count)
    {
        var (start, size) = _files.TryGetValue(path, out var f) ? f : throw new FileNotFoundException($"{path} isn't in the disc image.");
        return offset >= size ? [] : ReadRaw(start + offset, (int)Math.Min(count, size - offset));
    }

    public void Dispose() => _iso.Dispose();
}
