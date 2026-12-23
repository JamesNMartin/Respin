using System.Net.Sockets;

namespace WinConvert.Core.Nas;

public enum NasProblem
{
    Other,
    Unreachable,
    SignIn,
    Denied,
    Full,
    HostKey,
}

public class NasException(string message, NasProblem problem = NasProblem.Other, bool transient = false, Exception? inner = null) : Exception(message, inner)
{
    public NasProblem Problem { get; } = problem;
    public bool Transient { get; } = transient;
}

public sealed class NasHostKeyException(string fingerprint, bool changed, string message) : NasException(message, NasProblem.HostKey)
{
    public string Fingerprint { get; } = fingerprint;
    public bool Changed { get; } = changed;
}

public interface INasSession : IAsyncDisposable
{
    string? Note { get; }
    Task<bool> ExistsAsync(string path, CancellationToken ct);
    Task<bool> FolderExistsAsync(string path, CancellationToken ct);
    Task<long> SizeAsync(string path, CancellationToken ct);
    Task CreateFolderAsync(string path, CancellationToken ct);
    Task UploadAsync(Stream source, string path, Action<long> sent, CancellationToken ct);
    Task MoveAsync(string from, string to, bool replace, CancellationToken ct);
    Task DeleteAsync(string path, CancellationToken ct);
}

public static class NasSession
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    public static async Task<INasSession> OpenAsync(NasConnection connection, string? secret, CancellationToken ct = default)
    {
        if (connection.Validate() is { } error) throw new NasException(error);
        return connection.Protocol switch
        {
            NasProtocol.Sftp => await SftpNasSession.OpenAsync(connection, secret, ct),
            NasProtocol.Ftp => await FtpNasSession.OpenAsync(connection, secret, ct),
            _ => await SmbNasSession.OpenAsync(connection, secret, ct),
        };
    }

    internal static NasException Unreachable(NasConnection connection, Exception? inner = null)
    {
        var why = inner is SocketException socket ? socket.SocketErrorCode switch
        {
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "No device with that name was found on the network.",
            SocketError.ConnectionRefused => $"It isn't accepting {connection.Protocol.ToString().ToUpperInvariant()} connections on port {connection.EffectivePort}. Check that {connection.Protocol.ToString().ToUpperInvariant()} is turned on.",
            _ => "Check that it's turned on and that this PC is on the same network.",
        } : "Check that it's turned on and that this PC is on the same network.";
        return new NasException($"Can't reach {connection.Host}. {why}", NasProblem.Unreachable, transient: true, inner);
    }

    internal static NasException Lost(NasConnection connection, Exception inner) =>
        new($"The connection to {connection.Host} was lost.", NasProblem.Unreachable, transient: true, inner);

    internal static NasException SignInFailed(NasConnection connection, Exception? inner = null) =>
        new(connection.UsesKeyFile
            ? $"{connection.Host} didn't accept that user name or private key."
            : $"{connection.Host} didn't accept that user name or password.", NasProblem.SignIn, inner: inner);

    internal static NasException Denied(NasConnection connection, string path, Exception? inner = null) =>
        new($"{(connection.UserName.Length == 0 ? "Your Windows account" : $"\"{connection.UserName}\"")} isn't allowed to save in \"{path}\" on {connection.Host}.", NasProblem.Denied, inner: inner);

    internal static NasException Full(NasConnection connection, Exception? inner = null) =>
        new($"{connection.Host} is out of space.", NasProblem.Full, inner: inner);

    internal static async Task<TcpClient> ReachAsync(NasConnection connection, CancellationToken ct)
    {
        var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await client.ConnectAsync(connection.Host, connection.EffectivePort, timeout.Token);
            return client;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            throw Unreachable(connection);
        }
        catch (SocketException ex)
        {
            client.Dispose();
            throw Unreachable(connection, ex);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal static string Parent(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : slash == 0 ? "/" : path[..slash];
    }
}
