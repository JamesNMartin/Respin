using System.Globalization;
using System.Text;
using WinConvert.Core;
using WinConvert.Core.Nas;

namespace WinConvert.Cli;

internal static class NasCommand
{
    public static readonly OptionSpec[] Options =
    [
        new("json"),
        new("protocol", null, true),
        new("host", null, true),
        new("port", null, true),
        new("user", 'u', true),
        new("share", null, true),
        new("folder", null, true),
        new("key", null, true),
        new("music-folder", null, true),
        new("tv-folder", null, true),
        new("video-folder", null, true),
        new("password-stdin"),
        new("no-password"),
        new("accept-insecure-ftp"),
        new("trust-host-key", null, true),
        new("replace"),
        new("if-exists", null, true),
        new("quiet"),
    ];

    public static NasStore Store => new(Environment.GetEnvironmentVariable("WINCONVERT_NAS"));
    public static INasSecrets Secrets { get; } = new WindowsNasSecrets();

    public static NasConnection Find(string name) => Store.Find(name)
        ?? throw new UsageException($"No NAS connection named \"{name}\". Run \"winconvert-cli nas\" to list them.");

    public static async Task<int> RunAsync(ParsedArgs a)
    {
        var action = a.Positionals.FirstOrDefault()?.ToLowerInvariant() ?? "list";
        if (action is "list")
        {
            a.MaxPositionals(1);
            return List(a);
        }
        if (action is not ("add" or "test" or "remove" or "send"))
            throw new UsageException($"Unknown NAS action \"{action}\". Use list, add, test, remove or send.");
        if (a.Positionals.Count < 2) throw new UsageException($"Give the connection's name, as in: winconvert-cli nas {action} \"My NAS\"");
        if (action != "send") a.MaxPositionals(2);
        var name = a.Positionals[1];
        try
        {
            return action switch
            {
                "add" => await AddAsync(a, name),
                "test" => await TestAsync(a, Find(name)),
                "remove" => Remove(Find(name)),
                _ => await SendAsync(a, Find(name)),
            };
        }
        catch (NasException ex)
        {
            if (a.Has("json")) Program.WriteJson(new { Name = name, Ok = false, Error = ex.Message, Fingerprint = (ex as NasHostKeyException)?.Fingerprint });
            else Console.Error.WriteLine($"winconvert-cli: {ex.Message}");
            return ExitCodes.SomeFailed;
        }
    }

    private static int List(ParsedArgs a)
    {
        var all = Store.Load();
        if (a.Has("json"))
        {
            Program.WriteJson(all.Select(Describe));
            return ExitCodes.Ok;
        }
        if (all.Count == 0) Console.WriteLine("No NAS connections yet. Add one in WinConvert, or see \"winconvert-cli help nas\".");
        foreach (var c in all)
            Console.WriteLine($"{c.Name}: {NasUploader.Display(c, c.Folder).TrimEnd('\\', '/')}{(c.UserName.Length > 0 ? $" as {c.UserName}" : "")}{(c.Protocol == NasProtocol.Ftp ? " (not secure)" : "")}");
        return ExitCodes.Ok;
    }

    private static object Describe(NasConnection c) => new
    {
        c.Name,
        Protocol = c.Protocol.ToString().ToLowerInvariant(),
        c.Host,
        Port = c.EffectivePort,
        c.UserName,
        Share = c.Share.Length > 0 ? c.Share : null,
        c.Folder,
        MusicFolder = c.MusicPattern,
        TvFolder = c.ShowPattern,
        VideoFolder = c.VideoPattern,
        Secure = c.Protocol != NasProtocol.Ftp,
    };

    private static int Remove(NasConnection c)
    {
        Store.Delete(c.Id);
        Secrets.Delete(c.Id);
        Console.WriteLine($"Removed \"{c.Name}\". Nothing on the NAS was changed.");
        return ExitCodes.Ok;
    }

    private static async Task<int> TestAsync(ParsedArgs a, NasConnection c)
    {
        await using var uploader = new NasUploader(c, Secrets.Read(c.Id));
        var result = await uploader.TestAsync();
        Report(a, c, result, "works");
        return ExitCodes.Ok;
    }

    private static void Report(ParsedArgs a, NasConnection c, NasTestResult result, string done)
    {
        if (a.Has("json"))
        {
            Program.WriteJson(new { c.Name, Ok = true, result.CreatedFolder, result.Note });
            return;
        }
        Console.WriteLine($"\"{c.Name}\" {done}.{(result.CreatedFolder ? $" Created the folder {NasUploader.Display(c, c.Folder)}." : "")}");
        if (result.Note is not null) Console.Error.WriteLine($"note: {result.Note}");
    }

    private static async Task<int> AddAsync(ParsedArgs a, string name)
    {
        var existing = Store.Find(name);
        if (existing is not null && !a.Has("replace")) throw new UsageException($"A connection named \"{name}\" already exists. Add --replace to replace it.");
        var port = 0;
        if (a.Get("port") is { } p && (!int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
            throw new UsageException("--port must be a number from 1 to 65535.");
        var connection = new NasConnection
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
            Name = name,
            Protocol = a.Get("protocol")?.ToLowerInvariant() switch
            {
                "smb" => NasProtocol.Smb,
                "sftp" => NasProtocol.Sftp,
                "ftp" => NasProtocol.Ftp,
                null => throw new UsageException("Choose --protocol smb, sftp or ftp."),
                var other => throw new UsageException($"--protocol must be smb, sftp or ftp, not \"{other}\"."),
            },
            Host = a.Get("host") ?? throw new UsageException("Give the NAS's name or address with --host."),
            Port = port,
            UserName = a.Get("user") ?? "",
            Share = a.Get("share") ?? "",
            Folder = a.Get("folder") ?? "",
            KeyFile = a.Get("key") is { } key ? Path.GetFullPath(key) : null,
            MusicPattern = a.Get("music-folder") ?? NasConnection.DefaultMusicPattern,
            ShowPattern = a.Get("tv-folder") ?? NasConnection.DefaultShowPattern,
            VideoPattern = a.Get("video-folder") ?? NasConnection.DefaultVideoPattern,
            HostKey = a.Get("trust-host-key"),
            InsecureAccepted = a.Has("accept-insecure-ftp"),
        }.Normalize();

        if (connection.Protocol == NasProtocol.Ftp && !connection.InsecureAccepted)
        {
            Console.Error.WriteLine($"warning: {NasConnection.InsecureWarning}");
            if (Console.IsInputRedirected) throw new UsageException("Add --accept-insecure-ftp if you understand and want to use FTP anyway.");
            if (!Confirm("Use FTP anyway?")) return ExitCodes.Canceled;
            connection = connection with { InsecureAccepted = true };
        }
        if (connection.Validate() is { } error) throw new UsageException(error);

        var secret = ReadSecret(a, connection);
        NasTestResult result;
        try
        {
            result = await TryAsync(connection, secret);
        }
        catch (NasHostKeyException ex) when (!ex.Changed && !Console.IsInputRedirected)
        {
            Console.Error.WriteLine($"{connection.Host} identifies itself with this key: {ex.Fingerprint}");
            if (!Confirm("Is this your NAS?")) return ExitCodes.Canceled;
            connection = connection with { HostKey = ex.Fingerprint };
            result = await TryAsync(connection, secret);
        }
        catch (NasHostKeyException ex)
        {
            throw new NasHostKeyException(ex.Fingerprint, ex.Changed,
                $"{connection.Host} identifies itself with the key {ex.Fingerprint}. If this is your NAS, add --trust-host-key {ex.Fingerprint}");
        }
        Secrets.Write(connection.Id, connection.UserName, secret);
        Store.Upsert(connection);
        Report(a, connection, result, "works and is saved");
        return ExitCodes.Ok;
    }

    private static async Task<NasTestResult> TryAsync(NasConnection connection, string secret)
    {
        await using var uploader = new NasUploader(connection, secret);
        return await uploader.TestAsync();
    }

    private static string ReadSecret(ParsedArgs a, NasConnection connection)
    {
        if (a.Has("no-password") || (connection.Protocol == NasProtocol.Smb && connection.UserName.Length == 0)) return "";
        if (a.Has("password-stdin")) return Console.In.ReadLine() ?? "";
        if (Console.IsInputRedirected) throw new UsageException("Pass the password on standard input with --password-stdin, or add --no-password.");
        Console.Error.Write(connection.UsesKeyFile ? "Private key passphrase (empty if it has none): " : $"Password for {connection.UserName}: ");
        var typed = new StringBuilder();
        while (Console.ReadKey(intercept: true) is var key && key.Key != ConsoleKey.Enter)
        {
            if (key.Key == ConsoleKey.Backspace)
            {
                if (typed.Length > 0) typed.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                typed.Append(key.KeyChar);
            }
        }
        Console.Error.WriteLine();
        return typed.ToString();
    }

    private static bool Confirm(string question)
    {
        Console.Error.Write($"{question} Type yes to continue: ");
        return string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<int> SendAsync(ParsedArgs a, NasConnection connection)
    {
        if (a.Positionals.Count < 3) throw new UsageException("Give at least one file or folder to send.");
        var json = a.Has("json");
        var policy = ConvertCommand.ParsePolicy(a.Get("if-exists"));
        var files = InputExpander.Expand(a.Positionals.Skip(2)).Select(f => f.File).ToList();
        if (files.Count == 0) throw new UsageException("No audio or video files found.");
        var engine = Program.RequireEngine();
        var prober = new MediaProber(engine.Ffprobe);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        var display = new ProgressDisplay(enabled: !a.Has("quiet") && !Console.IsErrorRedirected);
        await using var uploader = new NasUploader(connection, Secrets.Read(connection.Id), policy);
        await uploader.ConnectAsync(cts.Token);

        var sent = new List<(string File, string? Path, string Status, string? Error)>();
        foreach (var file in files)
        {
            try
            {
                MediaInfo? info = null;
                try { info = await prober.ProbeAsync(file, cts.Token); }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { }
                var isVideo = info?.HasVideo ?? SupportedInputs.VideoExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);
                var remote = NasOrganizer.RemotePath(connection, file, isVideo, info?.Tags);
                var progress = new NasReporter(x => display.Status($"[{sent.Count}/{files.Count}] sending {Path.GetFileName(file)} {x.Fraction:P0} {x.SpeedText}"));
                var result = await uploader.SendAsync(file, remote, progress, cts.Token);
                sent.Add((file, NasUploader.Display(connection, result.RemotePath), result.Skipped ? "skipped" : "sent", null));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is NasException or IOException or UnauthorizedAccessException)
            {
                sent.Add((file, null, "failed", ex.Message));
            }
            display.Clear();
            var last = sent[^1];
            if (json) continue;
            if (last.Error is null) Console.WriteLine($"{last.Status,-10} {last.File} -> {last.Path}{(last.Status == "skipped" ? " already exists" : "")}");
            else Console.Error.WriteLine($"{last.Status,-10} {last.File}: {last.Error}");
        }
        display.Clear();
        if (json) Program.WriteJson(new { Nas = connection.Name, Files = sent.Select(s => new { s.File, s.Path, s.Status, s.Error }) });
        if (cts.IsCancellationRequested) return ExitCodes.Canceled;
        return sent.Any(s => s.Status == "failed") ? ExitCodes.SomeFailed : ExitCodes.Ok;
    }
}

internal sealed class NasReporter(Action<NasProgress> report) : IProgress<NasProgress>
{
    public void Report(NasProgress value) => report(value);
}
