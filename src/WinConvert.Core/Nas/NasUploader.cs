using System.Collections.Concurrent;
using System.Diagnostics;

namespace WinConvert.Core.Nas;

public sealed record NasProgress(long Sent, long Total, double BytesPerSecond)
{
    public double Fraction => Total > 0 ? Math.Clamp((double)Sent / Total, 0, 1) : 1;
    public string SpeedText => SpeedOf(BytesPerSecond);

    public static string SpeedOf(double bytesPerSecond) => bytesPerSecond switch
    {
        <= 0 => "",
        >= 100e6 => $"{bytesPerSecond / 1e6:0} MB/s",
        >= 1e6 => $"{bytesPerSecond / 1e6:0.0} MB/s",
        _ => $"{Math.Max(1, bytesPerSecond / 1e3):0} KB/s",
    };
}

public sealed record NasResult(bool Skipped, string RemotePath, bool Verified);

public sealed record NasTestResult(bool CreatedFolder, string? Note);

public sealed class NasUploader : IAsyncDisposable
{
    public const int DefaultParallel = 2;
    private const int Attempts = 3;
    private static readonly ConcurrentDictionary<(string Nas, string Path), bool> Leftovers = new();

    private readonly Func<CancellationToken, Task<INasSession>> _open;
    private readonly ExistingFilePolicy _policy;
    private readonly Stack<(INasSession Session, long Since)> _idle = [];
    private readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _folders = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _planning = new(1);

    public NasConnection Connection { get; }
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(3);

    public NasUploader(NasConnection connection, string? secret, ExistingFilePolicy policy = ExistingFilePolicy.Rename)
        : this(connection, ct => NasSession.OpenAsync(connection, secret, ct), policy) { }

    public NasUploader(NasConnection connection, Func<CancellationToken, Task<INasSession>> open, ExistingFilePolicy policy)
    {
        Connection = connection;
        _open = open;
        _policy = policy;
    }

    public static string Display(NasConnection connection, string remotePath) => connection.Protocol == NasProtocol.Smb
        ? $@"{connection.Address}\{remotePath.Replace('/', '\\')}"
        : $"{connection.Address}/{(remotePath.StartsWith('/') ? remotePath[1..] : remotePath)}";

    public static string InsideFolder(NasConnection connection, string remotePath)
    {
        var path = remotePath.Replace('\\', '/').Trim('/');
        var folder = connection.Folder.Replace('\\', '/').Trim('/');
        if (folder.Length > 0 && path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)) path = path[(folder.Length + 1)..];
        return path.Replace('/', '\\');
    }

    public Task<NasTestResult> TestAsync(CancellationToken ct = default) => UseAsync(async session =>
    {
        var created = !await session.FolderExistsAsync(Connection.Folder, ct);
        await EnsureFolderAsync(session, Connection.Folder, ct);
        var probe = NasOrganizer.Combine(Connection.Folder, TempName());
        using var content = new MemoryStream("WinConvert"u8.ToArray());
        try
        {
            await session.UploadAsync(content, probe, _ => { }, ct);
        }
        finally
        {
            await TryDeleteAsync(session, probe);
        }
        return new NasTestResult(created, session.Note);
    }, ct);

    public Task ConnectAsync(CancellationToken ct = default) => UseAsync(_ => Task.FromResult(true), ct);

    public Task<bool> ExistsAsync(string remotePath, CancellationToken ct = default) => UseAsync(s => s.ExistsAsync(remotePath, ct), ct);

    public async Task<NasResult> SendAsync(string localFile, string remotePath, IProgress<NasProgress>? progress = null, CancellationToken ct = default)
    {
        string? target = null;
        var replace = false;
        var temp = NasOrganizer.Combine(NasSession.Parent(remotePath), TempName());
        var moving = false;
        var started = false;
        for (var attempt = 1; ; attempt++)
        {
            INasSession? session = null;
            try
            {
                session = await RentAsync(ct);
                if (target is null)
                {
                    (target, replace) = await ReserveAsync(session, remotePath, ct);
                    if (target is null)
                    {
                        Return(session);
                        return new NasResult(true, remotePath, false);
                    }
                }
                await EnsureFolderAsync(session, NasSession.Parent(target), ct);
                var length = new FileInfo(localFile).Length;
                if (moving && !await session.ExistsAsync(temp, ct) && await session.ExistsAsync(target, ct) && await session.SizeAsync(target, ct) == length)
                {
                    Return(session);
                    return new NasResult(false, target, true);
                }
                moving = false;
                started = true;
                await UploadAsync(session, localFile, temp, length, progress, ct);
                var size = await session.SizeAsync(temp, ct);
                if (size >= 0 && size != length)
                    throw new NasException($"The copy on {Connection.Host} didn't match the original's size.", transient: true);
                moving = true;
                await session.MoveAsync(temp, target, replace, ct);
                await RemoveLeftoversAsync(session);
                Return(session);
                return new NasResult(false, target, size == length);
            }
            catch (Exception ex)
            {
                var again = ex is NasException { Transient: true } && attempt < Attempts && !ct.IsCancellationRequested;
                if (session is not null)
                {
                    if (again) await DisposeQuietlyAsync(session);
                    else await CleanUpAsync(session, temp, healthy: ex is NasException { Transient: false });
                }
                else if (!again && started)
                {
                    Leftovers[(Connection.Id, temp)] = true;
                }
                if (!again)
                {
                    if (target is not null)
                        lock (_reserved) _reserved.Remove(target);
                    ct.ThrowIfCancellationRequested();
                    throw;
                }
            }
            try
            {
                await Task.Delay(RetryDelay * attempt, ct);
            }
            catch (OperationCanceledException)
            {
                if (started) Leftovers[(Connection.Id, temp)] = true;
                throw;
            }
        }
    }

    private async Task UploadAsync(INasSession session, string localFile, string temp, long length, IProgress<NasProgress>? progress, CancellationToken ct)
    {
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct);
        watchdog.CancelAfter(StallTimeout);
        var clock = Stopwatch.StartNew();
        var gate = new object();
        long lastSent = 0;
        double lastTime = 0, speed = 0;
        progress?.Report(new NasProgress(0, length, 0));

        void Sent(long total)
        {
            lock (gate)
            {
                if (total <= lastSent) return;
                try { watchdog.CancelAfter(StallTimeout); }
                catch (ObjectDisposedException) { return; }
                var now = clock.Elapsed.TotalSeconds;
                if (now - lastTime < 0.2 && total < length) return;
                var current = (total - lastSent) / Math.Max(0.001, now - lastTime);
                speed = speed == 0 ? current : speed * 0.7 + current * 0.3;
                (lastSent, lastTime) = (total, now);
                progress?.Report(new NasProgress(Math.Min(total, length), length, speed));
            }
        }

        var source = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 18, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var upload = session.UploadAsync(source, temp, Sent, watchdog.Token);
        var closed = upload.ContinueWith(t =>
        {
            _ = t.Exception;
            source.Dispose();
        }, TaskScheduler.Default);
        try
        {
            await closed.WaitAsync(watchdog.Token);
            await upload;
        }
        catch (OperationCanceledException)
        {
            await Task.WhenAny(closed, Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None));
            ct.ThrowIfCancellationRequested();
            throw new NasException($"{Connection.Host} stopped responding.", NasProblem.Unreachable, transient: true);
        }
    }

    private async Task<(string? Target, bool Replace)> ReserveAsync(INasSession session, string wanted, CancellationToken ct)
    {
        await _planning.WaitAsync(ct);
        try
        {
            bool Reserved(string path)
            {
                lock (_reserved) return _reserved.Contains(path);
            }

            (string?, bool) Take(string path, bool replace)
            {
                lock (_reserved) _reserved.Add(path);
                return (path, replace);
            }

            if (!Reserved(wanted))
            {
                if (!await session.ExistsAsync(wanted, ct)) return Take(wanted, false);
                if (_policy == ExistingFilePolicy.Skip) return (null, false);
                if (_policy == ExistingFilePolicy.Overwrite) return Take(wanted, true);
            }
            var folder = NasSession.Parent(wanted);
            var name = Path.GetFileNameWithoutExtension(wanted);
            var extension = Path.GetExtension(wanted);
            for (var i = 2; ; i++)
            {
                var other = NasOrganizer.Combine(folder, $"{name} ({i}){extension}");
                if (!Reserved(other) && !await session.ExistsAsync(other, ct)) return Take(other, false);
            }
        }
        finally
        {
            _planning.Release();
        }
    }

    private async Task EnsureFolderAsync(INasSession session, string folder, CancellationToken ct)
    {
        if (folder.Length == 0 || folder == "/") return;
        lock (_folders)
            if (_folders.Contains(folder)) return;
        if (!await session.FolderExistsAsync(folder, ct))
        {
            await EnsureFolderAsync(session, NasSession.Parent(folder), ct);
            try
            {
                await session.CreateFolderAsync(folder, ct);
            }
            catch (NasException ex) when (!ex.Transient)
            {
                if (!await session.FolderExistsAsync(folder, ct)) throw;
            }
        }
        lock (_folders) _folders.Add(folder);
    }

    private async Task<T> UseAsync<T>(Func<INasSession, Task<T>> action, CancellationToken ct)
    {
        var session = await RentAsync(ct);
        try
        {
            var result = await action(session);
            Return(session);
            return result;
        }
        catch
        {
            await DisposeQuietlyAsync(session);
            throw;
        }
    }

    private async Task<INasSession> RentAsync(CancellationToken ct)
    {
        while (true)
        {
            (INasSession Session, long Since) idle;
            lock (_idle)
                if (!_idle.TryPop(out idle)) break;
            if (Stopwatch.GetElapsedTime(idle.Since) < IdleTimeout) return idle.Session;
            await DisposeQuietlyAsync(idle.Session);
        }
        return await _open(ct);
    }

    private void Return(INasSession session)
    {
        lock (_idle) _idle.Push((session, Stopwatch.GetTimestamp()));
    }

    private async Task CleanUpAsync(INasSession session, string temp, bool healthy)
    {
        if (healthy)
        {
            if (!await TryDeleteAsync(session, temp)) Leftovers[(Connection.Id, temp)] = true;
            Return(session);
            return;
        }
        await DisposeQuietlyAsync(session);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var fresh = await _open(timeout.Token);
            if (!await TryDeleteAsync(fresh, temp)) Leftovers[(Connection.Id, temp)] = true;
            await DisposeQuietlyAsync(fresh);
        }
        catch (Exception ex) when (ex is NasException or OperationCanceledException)
        {
            Leftovers[(Connection.Id, temp)] = true;
        }
    }

    private async Task RemoveLeftoversAsync(INasSession session)
    {
        foreach (var leftover in Leftovers.Keys.Where(k => k.Nas == Connection.Id))
        {
            if (!Leftovers.TryRemove(leftover, out _)) continue;
            if (await TryDeleteAsync(session, leftover.Path)) continue;
            Leftovers[leftover] = true;
            return;
        }
    }

    private static async Task<bool> TryDeleteAsync(INasSession session, string path)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await session.DeleteAsync(path, timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is NasException or OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task DisposeQuietlyAsync(INasSession session)
    {
        try { await session.DisposeAsync(); }
        catch (Exception) { }
    }

    private static string TempName() => $".winconvert-{Guid.NewGuid():N}.part";

    public async ValueTask DisposeAsync()
    {
        while (true)
        {
            (INasSession Session, long Since) idle;
            lock (_idle)
                if (!_idle.TryPop(out idle)) return;
            await DisposeQuietlyAsync(idle.Session);
        }
    }
}
