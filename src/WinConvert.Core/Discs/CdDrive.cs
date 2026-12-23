using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinConvert.Core.Discs;

public interface ICdDrive : IDisposable
{
    byte[] ReadToc();
    byte[]? ReadCdText();
    void ReadAudio(int sector, int count, byte[] buffer);
}

public sealed class CdDrive : ICdDrive
{
    public const int SectorSize = 2352;

    private const uint GenericRead = 0x80000000;
    private const uint ShareReadWrite = 0x3;
    private const uint OpenExisting = 3;
    private const uint IoctlReadToc = 0x00024000;
    private const uint IoctlReadTocEx = 0x00024054;
    private const uint IoctlRawRead = 0x0002403E;
    private const int TocSize = 804;
    private const byte CdTextFormat = 5;
    private const int CddaTrackMode = 2;

    private readonly SafeFileHandle _handle;

    public CdDrive(string path)
    {
        var letter = Path.GetPathRoot(Path.GetFullPath(path))![0];
        _handle = CreateFileW($@"\\.\{letter}:", GenericRead, ShareReadWrite, 0, OpenExisting, 0, 0);
        if (_handle.IsInvalid) throw Failure($"Couldn't open drive {letter}:");
    }

    public byte[] ReadToc()
    {
        var toc = new byte[TocSize];
        if (!DeviceIoControl(_handle, IoctlReadToc, null, 0, toc, toc.Length, out var read, 0))
            throw Failure("Couldn't read the disc's track list");
        return toc[..read];
    }

    public byte[]? ReadCdText()
    {
        var request = new byte[] { CdTextFormat, 0, 0, 0 };
        var buffer = new byte[4 + 18 * 256 * 8];
        return DeviceIoControl(_handle, IoctlReadTocEx, request, request.Length, buffer, buffer.Length, out var read, 0) && read > 4
            ? buffer[..read]
            : null;
    }

    public void ReadAudio(int sector, int count, byte[] buffer)
    {
        var request = new byte[16];
        BitConverter.TryWriteBytes(request.AsSpan(0), sector * 2048L);
        BitConverter.TryWriteBytes(request.AsSpan(8), count);
        BitConverter.TryWriteBytes(request.AsSpan(12), CddaTrackMode);
        var size = count * SectorSize;
        if (!DeviceIoControl(_handle, IoctlRawRead, request, request.Length, buffer, size, out var read, 0))
            throw Failure("Couldn't read the disc");
        if (read != size) throw new IOException("The drive returned less audio than expected.");
    }

    public void Dispose() => _handle.Dispose();

    private static IOException Failure(string what)
    {
        var error = Marshal.GetLastPInvokeError();
        return new IOException($"{what}: {new Win32Exception(error).Message}", unchecked((int)0x80070000) | error);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint code, byte[]? input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);
}
