using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace WinConvert.Core.Nas;

internal sealed class SftpNasSession : INasSession
{
    private readonly NasConnection _connection;
    private readonly SftpClient _client;
    private readonly List<IDisposable> _owned;

    private SftpNasSession(NasConnection connection, SftpClient client, List<IDisposable> owned)
    {
        _connection = connection;
        _client = client;
        _owned = owned;
    }

    public string? Note => null;

    public static async Task<INasSession> OpenAsync(NasConnection connection, string? secret, CancellationToken ct)
    {
        (await NasSession.ReachAsync(connection, ct)).Dispose();
        var owned = new List<IDisposable>();
        SftpClient? client = null;
        string? seen = null;
        try
        {
            var info = new ConnectionInfo(connection.Host, connection.EffectivePort, connection.UserName, Methods(connection, secret ?? "", owned))
            {
                Timeout = NasSession.ConnectTimeout,
            };
            client = new SftpClient(info) { OperationTimeout = TimeSpan.FromMinutes(2), KeepAliveInterval = TimeSpan.FromSeconds(15) };
            client.HostKeyReceived += (_, e) =>
            {
                seen = "SHA256:" + e.FingerPrintSHA256;
                e.CanTrust = string.Equals(seen, connection.HostKey, StringComparison.Ordinal);
            };
            await client.ConnectAsync(ct);
            var session = new SftpNasSession(connection, client, owned);
            client = null;
            return session;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NasException)
        {
            foreach (var item in owned) item.Dispose();
            if (seen is not null && !string.Equals(seen, connection.HostKey, StringComparison.Ordinal))
            {
                var changed = !string.IsNullOrEmpty(connection.HostKey);
                throw new NasHostKeyException(seen, changed, changed
                    ? $"{connection.Host} identified itself with a different key than last time, so WinConvert didn't sign in. " +
                      "This happens after a NAS is reinstalled or replaced, but it can also mean another device is posing as it."
                    : $"{connection.Host} hasn't been confirmed yet. Open this connection in WinConvert and test it.");
            }
            throw Translate(connection, "", ex);
        }
        finally
        {
            client?.Dispose();
        }
    }

    private static AuthenticationMethod[] Methods(NasConnection connection, string secret, List<IDisposable> owned)
    {
        if (connection.UsesKeyFile)
        {
            try
            {
                var key = secret.Length > 0 ? new PrivateKeyFile(connection.KeyFile!, secret) : new PrivateKeyFile(connection.KeyFile!);
                owned.Add(key);
                var method = new PrivateKeyAuthenticationMethod(connection.UserName, key);
                owned.Add(method);
                return [method];
            }
            catch (SshPassPhraseNullOrEmptyException ex)
            {
                throw new NasException("That private key needs its passphrase.", NasProblem.SignIn, inner: ex);
            }
            catch (Exception ex) when (ex is SshException or InvalidOperationException or NotSupportedException or IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            {
                throw new NasException(secret.Length > 0
                    ? "The private key can't be opened. Check the file and its passphrase."
                    : "The private key can't be opened. Check that it's an OpenSSH, PEM or PuTTY private key.", NasProblem.SignIn, inner: ex);
            }
        }
        var password = new PasswordAuthenticationMethod(connection.UserName, secret);
        var interactive = new KeyboardInteractiveAuthenticationMethod(connection.UserName);
        interactive.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
                prompt.Response = prompt.IsEchoed ? "" : secret;
        };
        owned.Add(password);
        owned.Add(interactive);
        return [password, interactive];
    }

    public Task<bool> ExistsAsync(string path, CancellationToken ct) => Run(path, () => _client.ExistsAsync(path, ct));

    public Task<bool> FolderExistsAsync(string path, CancellationToken ct) => Run(path, async () =>
    {
        try { return (await _client.GetAttributesAsync(path.Length == 0 ? "." : path, ct)).IsDirectory; }
        catch (SftpPathNotFoundException) { return false; }
    });

    public Task<long> SizeAsync(string path, CancellationToken ct) => Run(path, async () => (await _client.GetAttributesAsync(path, ct)).Size);

    public Task CreateFolderAsync(string path, CancellationToken ct) => Run(path, async () =>
    {
        await _client.CreateDirectoryAsync(path, ct);
        return true;
    });

    public Task UploadAsync(Stream source, string path, Action<long> sent, CancellationToken ct) => Run(path, async () =>
    {
        await _client.UploadFileAsync(source, path, true, new Reporter(sent), ct);
        return true;
    });

    public Task MoveAsync(string from, string to, bool replace, CancellationToken ct) => Run(to, async () =>
    {
        if (!replace)
        {
            await _client.RenameFileAsync(from, to, ct);
            return true;
        }
        try
        {
            await Task.Run(() => _client.RenameFile(from, to, isPosix: true), ct);
        }
        catch (Exception ex) when (ex is NotSupportedException or SftpException)
        {
            if (await _client.ExistsAsync(to, ct)) await _client.DeleteFileAsync(to, ct);
            await _client.RenameFileAsync(from, to, ct);
        }
        return true;
    });

    public Task DeleteAsync(string path, CancellationToken ct) => Run(path, async () =>
    {
        try { await _client.DeleteFileAsync(path, ct); }
        catch (SftpPathNotFoundException) { }
        return true;
    });

    private async Task<T> Run<T>(string path, Func<Task<T>> action)
    {
        try { return await action(); }
        catch (Exception ex) when (ex is not OperationCanceledException and not NasException) { throw Translate(_connection, path, ex); }
    }

    private static NasException Translate(NasConnection connection, string path, Exception ex) => ex switch
    {
        SftpPermissionDeniedException => NasSession.Denied(connection, path, ex),
        SshAuthenticationException => NasSession.SignInFailed(connection, ex),
        SftpPathNotFoundException => new NasException($"\"{path}\" doesn't exist on {connection.Host}.", inner: ex),
        SshConnectionException { DisconnectReason: Renci.SshNet.Messages.Transport.DisconnectReason.KeyExchangeFailed } =>
            new NasException($"{connection.Host} doesn't support any of the encryption methods WinConvert can use.", inner: ex),
        SshConnectionException or SshOperationTimeoutException or SocketException or ObjectDisposedException => NasSession.Lost(connection, ex),
        SftpException when ex.Message.Contains("space", StringComparison.OrdinalIgnoreCase) => NasSession.Full(connection, ex),
        SftpException => new NasException($"{connection.Host} couldn't save \"{path}\" ({ex.Message.TrimEnd('.')}). It may be out of space.", inner: ex),
        _ => new NasException($"{connection.Host}: {ex.Message}", inner: ex),
    };

    public async ValueTask DisposeAsync()
    {
        var closing = Task.Run(() =>
        {
            try { _client.Dispose(); }
            catch (Exception ex) when (ex is SshException or SocketException or IOException or ObjectDisposedException) { }
            foreach (var item in _owned) item.Dispose();
        });
        await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(10)));
    }

    private sealed class Reporter(Action<long> sent) : IProgress<UploadFileProgressReport>
    {
        public void Report(UploadFileProgressReport value) => sent((long)value.TotalBytesUploaded);
    }
}
