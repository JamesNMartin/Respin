using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WinConvert.Core.Nas;

public class FolderNasSession(string root, NasConnection connection) : INasSession
{
    private const int BufferSize = 1 << 20;

    public virtual string? Note => null;

    private string At(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or "..")) throw new NasException("That path isn't valid.");
        return parts.Length == 0 ? root : Path.Combine(root, Path.Combine(parts));
    }

    public Task<bool> ExistsAsync(string path, CancellationToken ct) => Run(path, () => Path.Exists(At(path)), ct);

    public Task<bool> FolderExistsAsync(string path, CancellationToken ct) => Run(path, () => Directory.Exists(At(path)), ct);

    public Task<long> SizeAsync(string path, CancellationToken ct) => Run(path, () => new FileInfo(At(path)).Length, ct);

    public Task CreateFolderAsync(string path, CancellationToken ct) => Run(path, () => Directory.CreateDirectory(At(path)).Exists, ct);

    public async Task UploadAsync(Stream source, string path, Action<long> sent, CancellationToken ct)
    {
        try
        {
            await using var target = new FileStream(At(path), new FileStreamOptions
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 0,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            });
            var buffer = new byte[BufferSize];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                sent(total);
            }
            await target.FlushAsync(ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Translate(path, ex); }
    }

    public Task MoveAsync(string from, string to, bool replace, CancellationToken ct) => Run(to, () =>
    {
        File.Move(At(from), At(to), replace);
        return true;
    }, ct);

    public Task DeleteAsync(string path, CancellationToken ct) => Run(path, () =>
    {
        File.Delete(At(path));
        return true;
    }, ct);

    private async Task<T> Run<T>(string path, Func<T> action, CancellationToken ct)
    {
        try { return await Task.Run(action, ct).WaitAsync(TimeSpan.FromMinutes(1), ct); }
        catch (TimeoutException ex) { throw NasSession.Lost(connection, ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Translate(path, ex); }
    }

    private NasException Translate(string path, Exception ex)
    {
        if (ex is UnauthorizedAccessException) return NasSession.Denied(connection, path, ex);
        return (ex.HResult & 0xFFFF) switch
        {
            5 or 19 or 65 => NasSession.Denied(connection, path, ex),
            39 or 112 => NasSession.Full(connection, ex),
            51 or 53 or 54 or 55 or 59 or 64 or 67 or 121 or 1231 or 1236 or 1450 => NasSession.Lost(connection, ex),
            _ => new NasException($"{connection.Host}: {ex.Message}", inner: ex),
        };
    }

    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}

internal sealed class SmbNasSession(NasConnection connection, string share, bool signedIn, bool otherUser) : FolderNasSession(share + @"\", connection)
{
    private const int LogonFailure = 1326, CredentialConflict = 1219;
    private const uint Disk = 1, Temporary = 4;

    private static readonly Dictionary<string, int> Open = new(StringComparer.OrdinalIgnoreCase);
    private readonly NasConnection _connection = connection;
    private bool _signedIn = signedIn;

    public override string? Note => otherUser ? $"Windows was already signed in to {_connection.Host} as someone else, so that sign-in is used." : null;

    public static async Task<INasSession> OpenAsync(NasConnection connection, string? secret, CancellationToken ct)
    {
        (await NasSession.ReachAsync(connection, ct)).Dispose();
        var share = connection.Address;
        var work = Task.Run(() => Connect(connection, share, secret), CancellationToken.None);
        try
        {
            return await work.WaitAsync(TimeSpan.FromMinutes(1), ct);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _ = work.ContinueWith(t => t.Result.DisposeAsync().AsTask(), TaskContinuationOptions.OnlyOnRanToCompletion);
            if (ex is TimeoutException) throw NasSession.Unreachable(connection, ex);
            throw;
        }
    }

    private static INasSession Connect(NasConnection connection, string share, string? secret)
    {
        lock (Open)
        {
            var resource = new NetResource { Type = Disk, RemoteName = share };
            var named = connection.UserName.Length > 0;
            var error = WNetAddConnection2W(ref resource, named ? secret ?? "" : null, named ? connection.UserName : null, Temporary);
            if (error == 0)
            {
                Open[share] = Open.GetValueOrDefault(share) + 1;
                return new SmbNasSession(connection, share, signedIn: true, otherUser: false);
            }
            if (error == CredentialConflict)
            {
                if (Directory.Exists(share + @"\")) return new SmbNasSession(connection, share, signedIn: false, otherUser: true);
                throw new NasException(
                    $"Windows is already signed in to {connection.Host} with a different account that can't open \"{connection.Share}\". " +
                    "Disconnect that network drive in File Explorer, or restart Windows, and try again.", NasProblem.SignIn);
            }
            throw error switch
            {
                5 => connection.UserName.Length > 0
                    ? NasSession.Denied(connection, connection.Share)
                    : new NasException($"{connection.Host} needs a user name and password.", NasProblem.SignIn),
                86 or LogonFailure or 1327 or 1330 or 1331 or 1909 or 2202 => NasSession.SignInFailed(connection),
                67 or 2250 => new NasException($"{connection.Host} has no shared folder named \"{connection.Share}\"."),
                1272 => new NasException($"{connection.Host} allows guests, which Windows blocks. Enter a user name and password.", NasProblem.SignIn),
                53 or 51 or 54 or 59 or 64 or 121 or 1203 or 1222 or 1231 => NasSession.Unreachable(connection),
                _ => new NasException($"Windows couldn't connect to {share} ({new Win32Exception(error).Message.TrimEnd('.')})."),
            };
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (!_signedIn) return;
        _signedIn = false;
        await Task.Run(() =>
        {
            lock (Open)
            {
                var share = _connection.Address;
                var left = Open.GetValueOrDefault(share) - 1;
                if (left > 0)
                {
                    Open[share] = left;
                    return;
                }
                Open.Remove(share);
                WNetCancelConnection2W(share, 0, false);
            }
        });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public uint Scope;
        public uint Type;
        public uint DisplayType;
        public uint Usage;
        public string? LocalName;
        public string RemoteName;
        public string? Comment;
        public string? Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2W(ref NetResource resource, string? password, string? userName, uint flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2W(string name, uint flags, [MarshalAs(UnmanagedType.Bool)] bool force);
}
