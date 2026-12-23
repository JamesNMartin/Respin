using System.Net.Sockets;
using FluentFTP;
using FluentFTP.Exceptions;

namespace WinConvert.Core.Nas;

internal sealed class FtpNasSession : INasSession
{
    private readonly NasConnection _connection;
    private readonly AsyncFtpClient _client;

    private FtpNasSession(NasConnection connection, AsyncFtpClient client)
    {
        _connection = connection;
        _client = client;
    }

    public string? Note => null;

    public static async Task<INasSession> OpenAsync(NasConnection connection, string? secret, CancellationToken ct)
    {
        if (!connection.InsecureAccepted) throw new NasException(NasConnection.InsecureWarning);
        (await NasSession.ReachAsync(connection, ct)).Dispose();
        var timeout = (int)NasSession.ConnectTimeout.TotalMilliseconds;
        var client = new AsyncFtpClient(connection.Host, connection.UserName, secret ?? "", connection.EffectivePort, new FtpConfig
        {
            EncryptionMode = FtpEncryptionMode.None,
            ConnectTimeout = timeout,
            ReadTimeout = 60000,
            DataConnectionConnectTimeout = timeout,
            DataConnectionReadTimeout = 60000,
            RetryAttempts = 1,
            UploadDataType = FtpDataType.Binary,
            SocketKeepAlive = true,
        });
        try
        {
            await client.Connect(ct);
            return new FtpNasSession(connection, client);
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
            throw Translate(connection, "", ex);
        }
    }

    public Task<bool> ExistsAsync(string path, CancellationToken ct) => Run(path, ct, async () => await _client.FileExists(path, ct) || await _client.DirectoryExists(path, ct));

    public Task<bool> FolderExistsAsync(string path, CancellationToken ct) => Run(path, ct, async () => path.Length == 0 || await _client.DirectoryExists(path, ct));

    public Task<long> SizeAsync(string path, CancellationToken ct) => Run(path, ct, async () =>
    {
        var size = await _client.GetFileSize(path, -1, ct);
        return size >= 0 ? size : (await _client.GetObjectInfo(path, false, ct))?.Size ?? -1;
    });

    public Task CreateFolderAsync(string path, CancellationToken ct) => Run(path, ct, () => _client.CreateDirectory(path, false, ct));

    public Task UploadAsync(Stream source, string path, Action<long> sent, CancellationToken ct) => Run(path, ct, async () =>
    {
        var status = await _client.UploadStream(source, path, FtpRemoteExists.OverwriteInPlace, false, new Reporter(sent), ct);
        if (status != FtpStatus.Success) throw new NasException($"{_connection.Host} didn't finish receiving the file.", transient: true);
        return true;
    });

    public Task MoveAsync(string from, string to, bool replace, CancellationToken ct) => Run(to, ct, async () =>
    {
        if (replace && await _client.FileExists(to, ct)) await _client.DeleteFile(to, ct);
        await _client.Rename(from, to, ct);
        return true;
    });

    public Task DeleteAsync(string path, CancellationToken ct) => Run(path, ct, async () =>
    {
        if (await _client.FileExists(path, ct)) await _client.DeleteFile(path, ct);
        return true;
    });

    private async Task<T> Run<T>(string path, CancellationToken ct, Func<Task<T>> action)
    {
        try { return await action(); }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception ex) when (ex is not NasException) { throw Translate(_connection, path, ex); }
    }

    private static NasException Translate(NasConnection connection, string path, Exception ex)
    {
        for (var inner = ex; inner is not null; inner = inner.InnerException)
        {
            if (inner is FtpAuthenticationException) return NasSession.SignInFailed(connection, ex);
            if (inner is FtpCommandException command)
            {
                return command.CompletionCode switch
                {
                    "530" or "430" => NasSession.SignInFailed(connection, ex),
                    "550" or "553" or "532" => NasSession.Denied(connection, path, ex),
                    "452" or "552" => NasSession.Full(connection, ex),
                    "421" or "425" or "426" => NasSession.Lost(connection, ex),
                    _ => new NasException($"{connection.Host}: {command.Message.TrimEnd('.')}.", inner: ex),
                };
            }
            if (inner is SocketException or TimeoutException or IOException or FtpMissingSocketException or ObjectDisposedException or OperationCanceledException)
                return NasSession.Lost(connection, ex);
        }
        return new NasException($"{connection.Host}: {ex.Message}", inner: ex);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _client.Disconnect(timeout.Token);
        }
        catch (Exception) { }
        _client.Dispose();
    }

    private sealed class Reporter(Action<long> sent) : IProgress<FtpProgress>
    {
        public void Report(FtpProgress value) => sent(value.TransferredBytes);
    }
}
