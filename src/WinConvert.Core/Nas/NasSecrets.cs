using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace WinConvert.Core.Nas;

public interface INasSecrets
{
    string? Read(string id);
    void Write(string id, string userName, string secret);
    void Delete(string id);
}

public sealed class WindowsNasSecrets : INasSecrets
{
    private const uint Generic = 1, PersistLocalMachine = 2;
    private const int NotFound = 1168;
    private const int MaxBytes = 2560;

    private static string Target(string id) => $"Respin:nas:{id}";

    // The app was called WinConvert before; passwords saved then are still found, and removed with the connection.
    private static string LegacyTarget(string id) => $"WinConvert:nas:{id}";

    public string? Read(string id)
    {
        if (!CredReadW(Target(id), Generic, 0, out var handle) && !CredReadW(LegacyTarget(id), Generic, 0, out handle)) return null;
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(handle);
            if (credential.Blob == IntPtr.Zero || credential.BlobSize == 0) return "";
            var bytes = new byte[credential.BlobSize];
            Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
            return Encoding.Unicode.GetString(bytes);
        }
        finally
        {
            CredFree(handle);
        }
    }

    public void Write(string id, string userName, string secret)
    {
        var bytes = Encoding.Unicode.GetBytes(secret);
        if (bytes.Length > MaxBytes) throw new NasException("That password is too long for Windows to store.");
        var blob = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = Generic,
                TargetName = Target(id),
                BlobSize = (uint)bytes.Length,
                Blob = blob,
                Persist = PersistLocalMachine,
                UserName = userName,
            };
            if (!CredWriteW(ref credential, 0))
                throw new NasException($"Windows couldn't store the password ({new Win32Exception(Marshal.GetLastPInvokeError()).Message.TrimEnd('.')}).");
        }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
        }
    }

    public void Delete(string id)
    {
        foreach (var target in new[] { Target(id), LegacyTarget(id) })
            if (!CredDeleteW(target, Generic, 0) && Marshal.GetLastPInvokeError() is var error and not NotFound)
                throw new NasException($"Windows couldn't remove the saved password ({new Win32Exception(error).Message.TrimEnd('.')}).");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWriteW(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
