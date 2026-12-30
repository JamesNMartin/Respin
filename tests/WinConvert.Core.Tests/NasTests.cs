using System.Security.Cryptography;
using WinConvert.Core.Nas;

namespace WinConvert.Core.Tests;

public sealed class NasPlanTests
{
    private static readonly NasConnection Nas = new() { Name = "Home", Host = "nas", Share = "media", Protocol = NasProtocol.Smb };

    private static Dictionary<string, string> Tags(params (string Key, string Value)[] tags) =>
        tags.ToDictionary(t => t.Key, t => t.Value, StringComparer.OrdinalIgnoreCase);

    [Theory]
    [InlineData("Track.mp3", "Queen", "Jazz", "Music/Queen/Jazz/Track.mp3")]
    [InlineData("Track.mp3", "AC/DC", "Who?", "Music/AC-DC/Who_/Track.mp3")]
    [InlineData("Track.mp3", null, "Jazz", "Music/Jazz/Track.mp3")]
    [InlineData("Track.mp3", null, null, "Music/Track.mp3")]
    [InlineData("Track.mp3", "..", null, "Music/Track.mp3")]
    [InlineData("Track.mp3", "{name}", null, "Music/{name}/Track.mp3")]
    public void Music_is_sorted_by_artist_and_album(string file, string? artist, string? album, string expected)
    {
        var tags = Tags([.. new[] { ("artist", artist), ("album", album) }.Where(t => t.Item2 is not null).Select(t => (t.Item1, t.Item2!))]);
        var path = NasOrganizer.RemotePath(Nas, $@"C:\out\{file}", false, tags);
        Assert.Equal(expected, path);
        Assert.DoesNotContain(path.Split('/'), p => p is "." or "..");
    }

    [Fact]
    public void Album_artist_wins_over_artist()
        => Assert.Equal("Music/Various/Hits/a.mp3", NasOrganizer.RemotePath(Nas, @"C:\a.mp3", false, Tags(("artist", "Queen"), ("album_artist", "Various"), ("album", "Hits"))));

    [Theory]
    [InlineData("The Wire S02E05.mkv", "TV Shows/The Wire/Season 02/The Wire S02E05.mkv")]
    [InlineData("the.wire.s02e05.1080p.mkv", "TV Shows/the wire/Season 02/the.wire.s02e05.1080p.mkv")]
    [InlineData("The Wire - 2x05 - Undertow.mp4", "TV Shows/The Wire/Season 02/The Wire - 2x05 - Undertow.mp4")]
    [InlineData("Heat (1995).mkv", "Videos/Heat (1995).mkv")]
    [InlineData("Clip 1920x1080.mkv", "Videos/Clip 1920x1080.mkv")]
    [InlineData("S01E02.mkv", "Videos/S01E02.mkv")]
    [InlineData("What {if} S01E02.mkv", "TV Shows/What {if}/Season 01/What {if} S01E02.mkv")]
    public void Videos_are_sorted_into_shows_and_others(string file, string expected)
        => Assert.Equal(expected, NasOrganizer.RemotePath(Nas, $@"C:\out\{file}", true, null));

    [Fact]
    public void Show_tags_are_used()
        => Assert.Equal("TV Shows/Lost/Season 03/Pilot.mp4", NasOrganizer.RemotePath(Nas, @"C:\Pilot.mp4", true, Tags(("show", "Lost"), ("season_number", "3"))));

    [Fact]
    public void Base_folder_and_custom_patterns_apply()
    {
        var nas = Nas with { Folder = "/volume1/media", Protocol = NasProtocol.Sftp, VideoPattern = "", MusicPattern = @"{genre}/{year}\{name}" };
        Assert.Equal("/volume1/media/x.mkv", NasOrganizer.RemotePath(nas, @"C:\x.mkv", true, null));
        Assert.Equal("/volume1/media/Rock/1999/song/song.mp3", NasOrganizer.RemotePath(nas, @"C:\song.mp3", false, Tags(("genre", "Rock"), ("date", "1999-03-01"))));
    }

    [Theory]
    [InlineData(NasConnection.DefaultMusicPattern, @"Music\Artist\Album")]
    [InlineData(NasConnection.DefaultShowPattern, @"TV Shows\Show\Season 01")]
    [InlineData("Rips/{genre}", @"Rips\Genre")]
    [InlineData("", "the main folder")]
    public void Examples_are_readable(string pattern, string expected) => Assert.Equal(expected, NasOrganizer.Example(pattern));

    [Theory]
    [InlineData("", "Videos/a.mkv", @"Videos\a.mkv")]
    [InlineData("/volume1/media", "/volume1/media/Videos/a.mkv", @"Videos\a.mkv")]
    [InlineData("app", "apple/a.mkv", @"apple\a.mkv")]
    public void Paths_are_shown_inside_the_chosen_folder(string folder, string path, string expected) =>
        Assert.Equal(expected, NasUploader.InsideFolder(new NasConnection { Folder = folder }, path));

    [Theory]
    [InlineData("{show}", null)]
    [InlineData(@"TV\{Show}\{season:00}", null)]
    [InlineData("", null)]
    [InlineData("{nope}", "Unknown field")]
    [InlineData(@"..\x", "folders")]
    [InlineData("{album", "no matching")]
    public void Folder_patterns_are_checked(string pattern, string? expected)
    {
        var error = NasOrganizer.Validate(pattern);
        if (expected is null) Assert.Null(error);
        else Assert.Contains(expected, error);
    }

    [Theory]
    [InlineData(NasProtocol.Smb, @"\\nas\media\Converted\New", "nas", "media", "Converted/New", 0)]
    [InlineData(NasProtocol.Smb, "smb://nas/media", "nas", "media", "", 0)]
    [InlineData(NasProtocol.Sftp, "sftp://192.168.1.5:2222/volume1/media", "192.168.1.5", "", "/volume1/media", 2222)]
    [InlineData(NasProtocol.Ftp, "ftp://nas.local/", "nas.local", "", "", 0)]
    [InlineData(NasProtocol.Sftp, "nas:22", "nas", "", "", 0)]
    [InlineData(NasProtocol.Sftp, "fe80::1", "fe80::1", "", "", 0)]
    public void Pasted_addresses_are_understood(NasProtocol protocol, string typed, string host, string share, string folder, int port)
    {
        var c = new NasConnection { Name = "x", Protocol = protocol, Host = typed }.Normalize();
        Assert.Equal((host, share, folder, port), (c.Host, c.Share, c.Folder, c.Port));
    }

    [Fact]
    public void Share_with_subfolders_is_split()
    {
        var c = (Nas with { Share = @"media\Films", Folder = @"\New\" }).Normalize();
        Assert.Equal(("media", "Films/New"), (c.Share, c.Folder));
    }

    [Fact]
    public void Ftp_must_be_acknowledged()
    {
        var ftp = new NasConnection { Name = "x", Protocol = NasProtocol.Ftp, Host = "nas", UserName = "u" };
        Assert.Contains("isn't secure", ftp.Validate());
        Assert.Null((ftp with { InsecureAccepted = true }).Validate());
        Assert.False((ftp with { InsecureAccepted = true, Protocol = NasProtocol.Sftp }).Normalize().InsecureAccepted);
    }

    [Fact]
    public async Task Unacknowledged_ftp_is_never_opened()
    {
        var ftp = new NasConnection { Name = "x", Protocol = NasProtocol.Ftp, Host = "127.0.0.1", Port = 9, UserName = "u" };
        var ex = await Assert.ThrowsAsync<NasException>(() => NasSession.OpenAsync(ftp, "p"));
        Assert.Contains("isn't secure", ex.Message);
    }

    [Theory]
    [InlineData("", "nas", "media", "", "name")]
    [InlineData("x", "", "media", "", "address")]
    [InlineData("x", "nas", "", "", "shared folder")]
    [InlineData("x", "na s", "media", "", "isn't valid")]
    [InlineData("x", "nas", "media", "a/../b", "can't contain")]
    [InlineData("x", "nas", "media", "a\nb", "control")]
    public void Bad_connections_are_refused(string name, string host, string share, string folder, string expected)
        => Assert.Contains(expected, (Nas with { Name = name, Host = host, Share = share, Folder = folder }).Validate());

    [Fact]
    public void Saved_connections_round_trip_without_the_password()
    {
        var file = Path.Combine(Path.GetTempPath(), $"nas-{Guid.NewGuid():N}.json");
        try
        {
            var store = new NasStore(file);
            var c = Nas with { UserName = "me", HostKey = "SHA256:abc" };
            store.Upsert(c);
            store.Upsert(c with { UserName = "you" });
            Assert.Equal("you", Assert.Single(store.Load()).UserName);
            Assert.Equal(c.Id, store.Find("hOME")!.Id);
            Assert.DoesNotContain("password", File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
            Assert.True(store.Delete(c.Id));
            Assert.Empty(store.Load());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Passwords_are_kept_by_Windows()
    {
        var secrets = new WindowsNasSecrets();
        var id = "test-" + Guid.NewGuid().ToString("N");
        Assert.Null(secrets.Read(id));
        try
        {
            secrets.Write(id, "me", "pä$$ wörd");
            Assert.Equal("pä$$ wörd", secrets.Read(id));
            secrets.Write(id, "me", "");
            Assert.Equal("", secrets.Read(id));
        }
        finally
        {
            secrets.Delete(id);
        }
        Assert.Null(secrets.Read(id));
        secrets.Delete(id);
    }
}

public sealed class NasUploaderTests : IDisposable
{
    private static readonly NasConnection Nas = new() { Name = "Home", Host = "nas", Share = "media" };
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "WinConvertNas", Guid.NewGuid().ToString("N"));
    private string Remote => Path.Combine(_dir, "remote");

    public NasUploaderTests() => Directory.CreateDirectory(Remote);

    public void Dispose() => Directory.Delete(_dir, true);

    private string Local(string name, int size = 1000, int seed = 1)
    {
        var path = Path.Combine(_dir, name);
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private NasUploader Uploader(ExistingFilePolicy policy = ExistingFilePolicy.Rename, Func<int, INasSession>? open = null, TimeSpan? stall = null, TimeSpan? idle = null)
    {
        var opened = 0;
        return new NasUploader(Nas, _ => Task.FromResult(open?.Invoke(++opened) ?? new FolderNasSession(Remote, Nas)), policy)
        {
            RetryDelay = TimeSpan.FromMilliseconds(10),
            StallTimeout = stall ?? TimeSpan.FromSeconds(30),
            IdleTimeout = idle ?? TimeSpan.FromSeconds(30),
        };
    }

    private string[] RemoteFiles() => [.. Directory.EnumerateFiles(Remote, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Remote, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task File_arrives_whole_with_progress()
    {
        await using var uploader = Uploader();
        var local = Local("a.mp3", 5_000_000);
        var seen = new List<NasProgress>();
        var result = await uploader.SendAsync(local, "Music/Queen/a.mp3", new Recorder(seen));
        Assert.Equal(new NasResult(false, "Music/Queen/a.mp3", true), result);
        Assert.Equal(["Music/Queen/a.mp3"], RemoteFiles());
        Assert.Equal(File.ReadAllBytes(local), File.ReadAllBytes(Path.Combine(Remote, "Music/Queen/a.mp3")));
        Assert.Equal(0, seen[0].Sent);
        Assert.Equal(1, seen[^1].Fraction);
        Assert.True(seen.Zip(seen.Skip(1)).All(p => p.First.Sent <= p.Second.Sent));
    }

    [Theory]
    [InlineData(ExistingFilePolicy.Rename, false, "a (2).mp3")]
    [InlineData(ExistingFilePolicy.Overwrite, false, "a.mp3")]
    [InlineData(ExistingFilePolicy.Skip, true, "a.mp3")]
    public async Task Existing_files_follow_the_chosen_rule(ExistingFilePolicy policy, bool skipped, string path)
    {
        File.WriteAllText(Path.Combine(Remote, "a.mp3"), "old");
        await using var uploader = Uploader(policy);
        var result = await uploader.SendAsync(Local("a.mp3"), "a.mp3");
        Assert.Equal((skipped, path), (result.Skipped, result.RemotePath));
        Assert.Equal(policy == ExistingFilePolicy.Overwrite ? 1000 : 3, new FileInfo(Path.Combine(Remote, "a.mp3")).Length);
    }

    [Fact]
    public async Task Two_files_with_the_same_name_never_replace_each_other()
    {
        await using var uploader = Uploader(ExistingFilePolicy.Overwrite);
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => uploader.SendAsync(Local($"{i}.bin", 200_000, i), "Videos/Same.mkv")));
        Assert.Equal(6, results.Select(r => r.RemotePath).Distinct().Count());
        Assert.Equal(6, RemoteFiles().Length);
    }

    [Fact]
    public async Task A_dropped_connection_is_retried()
    {
        await using var uploader = Uploader(open: n => new FlakySession(Remote, failAfter: n < 3 ? 100_000 : null));
        var local = Local("big.mkv", 3_000_000);
        var result = await uploader.SendAsync(local, "big.mkv");
        Assert.True(result.Verified);
        Assert.Equal(["big.mkv"], RemoteFiles());
        Assert.Equal(File.ReadAllBytes(local), File.ReadAllBytes(Path.Combine(Remote, "big.mkv")));
    }

    [Fact]
    public async Task Giving_up_leaves_nothing_behind()
    {
        await using var uploader = Uploader(open: n => new FlakySession(Remote, failAfter: 100_000));
        var ex = await Assert.ThrowsAsync<NasException>(() => uploader.SendAsync(Local("big.mkv", 3_000_000), "big.mkv"));
        Assert.Equal(NasProblem.Unreachable, ex.Problem);
        Assert.Empty(RemoteFiles());
    }

    [Fact]
    public async Task What_a_lost_nas_kept_is_removed_by_the_next_upload()
    {
        var nas = Nas with { Id = Guid.NewGuid().ToString("N") };
        var opened = 0;
        await using (var lost = new NasUploader(nas, _ => ++opened == 1
            ? Task.FromResult<INasSession>(new FlakySession(Remote, failAfter: 100_000))
            : throw new NasException("gone", NasProblem.Unreachable, transient: true), ExistingFilePolicy.Rename) { RetryDelay = TimeSpan.FromMilliseconds(10) })
            await Assert.ThrowsAsync<NasException>(() => lost.SendAsync(Local("a.mkv", 300_000), "Videos/a.mkv"));
        Assert.EndsWith(".part", Assert.Single(RemoteFiles()));

        await using var back = new NasUploader(nas, _ => Task.FromResult<INasSession>(new FolderNasSession(Remote, nas)), ExistingFilePolicy.Rename);
        await back.SendAsync(Local("b.mkv"), "Videos/b.mkv");
        Assert.Equal(["Videos/b.mkv"], RemoteFiles());
    }

    [Fact]
    public async Task A_stalled_upload_is_noticed()
    {
        await using var uploader = Uploader(open: n => new FlakySession(Remote, stall: n == 1), stall: TimeSpan.FromMilliseconds(300));
        var result = await uploader.SendAsync(Local("big.mkv", 3_000_000), "big.mkv");
        Assert.True(result.Verified);
        Assert.Equal(["big.mkv"], RemoteFiles());
    }

    [Fact]
    public async Task Canceling_removes_the_partial_file()
    {
        await using var uploader = Uploader(open: _ => new FlakySession(Remote, stall: true));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var sending = uploader.SendAsync(Local("big.mkv", 3_000_000), "big.mkv", null, cts.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        Assert.Empty(RemoteFiles());
    }

    [Fact]
    public async Task A_short_copy_is_not_accepted()
    {
        await using var uploader = Uploader(open: _ => new FlakySession(Remote, truncate: true));
        var ex = await Assert.ThrowsAsync<NasException>(() => uploader.SendAsync(Local("a.mp3"), "a.mp3"));
        Assert.Contains("didn't match", ex.Message);
        Assert.Empty(RemoteFiles());
    }

    [Fact]
    public async Task The_original_is_closed_once_sending_ends()
    {
        await using var good = Uploader();
        await using var bad = Uploader(open: _ => new FlakySession(Remote, truncate: true));
        for (var i = 0; i < 100; i++)
        {
            var local = Local($"{i}.mp3");
            await good.SendAsync(local, $"{i}.mp3");
            using (new FileStream(local, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            if (i % 10 != 0) continue;
            await Assert.ThrowsAsync<NasException>(() => bad.SendAsync(local, "bad.mp3"));
            using (new FileStream(local, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
    }

    [Fact]
    public async Task A_connection_lost_while_renaming_does_not_send_the_file_twice()
    {
        await using var uploader = Uploader(open: n => new FlakySession(Remote, loseAfterMove: n == 1));
        var result = await uploader.SendAsync(Local("a.mp3"), "a.mp3");
        Assert.Equal(("a.mp3", true), (result.RemotePath, result.Verified));
        Assert.Equal(["a.mp3"], RemoteFiles());
    }

    [Fact]
    public async Task Connections_are_reused_but_not_when_stale()
    {
        var opened = 0;
        INasSession Open(int n)
        {
            opened = n;
            return new FolderNasSession(Remote, Nas);
        }
        await using (var uploader = Uploader(open: Open))
        {
            await uploader.SendAsync(Local("a.mp3"), "a.mp3");
            await uploader.SendAsync(Local("b.mp3"), "b.mp3");
            Assert.Equal(1, opened);
        }
        await using (var uploader = Uploader(open: Open, idle: TimeSpan.Zero))
        {
            await uploader.SendAsync(Local("c.mp3"), "c.mp3");
            await uploader.SendAsync(Local("d.mp3"), "d.mp3");
            Assert.Equal(2, opened);
        }
    }

    [Fact]
    public async Task Testing_creates_the_folder_and_cleans_up()
    {
        await using var uploader = new NasUploader(Nas with { Folder = "New/Deep" }, _ => Task.FromResult<INasSession>(new FolderNasSession(Remote, Nas)), ExistingFilePolicy.Rename);
        Assert.True((await uploader.TestAsync()).CreatedFolder);
        Assert.False((await uploader.TestAsync()).CreatedFolder);
        Assert.True(Directory.Exists(Path.Combine(Remote, "New", "Deep")));
        Assert.Empty(RemoteFiles());
    }

    private sealed class Recorder(List<NasProgress> seen) : IProgress<NasProgress>
    {
        public void Report(NasProgress value) => seen.Add(value);
    }


    private sealed class FlakySession(string root, long? failAfter = null, bool stall = false, bool truncate = false, bool loseAfterMove = false) : INasSession
    {
        private readonly FolderNasSession _inner = new(root, Nas);

        public string? Note => null;
        public Task<bool> ExistsAsync(string path, CancellationToken ct) => _inner.ExistsAsync(path, ct);
        public Task<bool> FolderExistsAsync(string path, CancellationToken ct) => _inner.FolderExistsAsync(path, ct);
        public Task<long> SizeAsync(string path, CancellationToken ct) => _inner.SizeAsync(path, ct);
        public Task CreateFolderAsync(string path, CancellationToken ct) => _inner.CreateFolderAsync(path, ct);
        public Task DeleteAsync(string path, CancellationToken ct) => _inner.DeleteAsync(path, ct);
        public ValueTask DisposeAsync() => _inner.DisposeAsync();

        public async Task MoveAsync(string from, string to, bool replace, CancellationToken ct)
        {
            await _inner.MoveAsync(from, to, replace, ct);
            if (loseAfterMove) throw new NasException("lost", NasProblem.Unreachable, transient: true);
        }

        public async Task UploadAsync(Stream source, string path, Action<long> sent, CancellationToken ct)
        {
            if (truncate)
            {
                await _inner.UploadAsync(new MemoryStream(new byte[10]), path, sent, ct);
                return;
            }
            if (failAfter is null && !stall)
            {
                await _inner.UploadAsync(source, path, sent, ct);
                return;
            }
            var part = new byte[failAfter ?? 50_000];
            await source.ReadExactlyAsync(part, ct);
            await _inner.UploadAsync(new MemoryStream(part), path, sent, ct);
            if (stall) await Task.Delay(Timeout.Infinite, ct);
            throw new NasException("lost", NasProblem.Unreachable, transient: true);
        }
    }
}

public sealed class NasServerFactAttribute : FactAttribute
{
    public NasServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WINCONVERT_TEST_NAS")))
            Skip = "Set WINCONVERT_TEST_NAS to run against tests/nas-servers.";
    }
}

public sealed class NasServerTheoryAttribute : TheoryAttribute
{
    public NasServerTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WINCONVERT_TEST_NAS")))
            Skip = "Set WINCONVERT_TEST_NAS to run against tests/nas-servers.";
    }
}

public sealed class NasServerTests : IDisposable
{
    private const string Password = "nas-test-password";
    private static readonly string Host = Environment.GetEnvironmentVariable("WINCONVERT_TEST_NAS") ?? "";
    private static readonly string? KeyFile = Environment.GetEnvironmentVariable("WINCONVERT_TEST_NAS_KEY");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "WinConvertNas", Guid.NewGuid().ToString("N"));
    private readonly string _folder = "test " + Guid.NewGuid().ToString("N")[..8];

    public NasServerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private async Task<NasConnection> ConnectionAsync(NasProtocol protocol, string root = "media")
    {
        var c = new NasConnection
        {
            Name = "Test",
            Protocol = protocol,
            Host = Host,
            UserName = "nas",
            Port = protocol switch { NasProtocol.Sftp => 2222, NasProtocol.Ftp => 2121, _ => 0 },
            Share = protocol == NasProtocol.Smb ? root : "",
            Folder = protocol == NasProtocol.Smb ? _folder : $"{root}/{_folder}",
            InsecureAccepted = protocol == NasProtocol.Ftp,
        };
        return protocol == NasProtocol.Sftp ? await TrustAsync(c) : c;
    }

    private static async Task<NasConnection> TrustAsync(NasConnection c)
    {
        var unknown = await Assert.ThrowsAsync<NasHostKeyException>(() => NasSession.OpenAsync(c, Password));
        Assert.False(unknown.Changed);
        Assert.StartsWith("SHA256:", unknown.Fingerprint);
        return c with { HostKey = unknown.Fingerprint };
    }

    private string Local(string name, int size)
    {
        var path = Path.Combine(_dir, name);
        var bytes = new byte[size];
        RandomNumberGenerator.Fill(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [NasServerTheory]
    [InlineData(NasProtocol.Sftp)]
    [InlineData(NasProtocol.Ftp)]
    [InlineData(NasProtocol.Smb)]
    public async Task Files_are_sent_and_organized(NasProtocol protocol)
    {
        var c = await ConnectionAsync(protocol);
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["artist"] = "Björk 音楽", ["album"] = "It's (Live) [1994]" };
        var song = Local("Söng #1 & more.mp3", 3_000_000);
        var remote = NasOrganizer.RemotePath(c, song, false, tags);
        Assert.EndsWith("/Music/Björk 音楽/It's (Live) [1994]/Söng #1 & more.mp3", "/" + remote);

        await using (var uploader = new NasUploader(c, Password))
        {
            Assert.True((await uploader.TestAsync()).CreatedFolder);
            Assert.False((await uploader.TestAsync()).CreatedFolder);
            Assert.False(await uploader.ExistsAsync(remote));
            var fractions = new List<double>();
            Assert.Equal(new NasResult(false, remote, true), await uploader.SendAsync(song, remote, new Report(p => fractions.Add(p.Fraction))));
            Assert.Equal(1, fractions[^1]);
            Assert.True(await uploader.ExistsAsync(remote));
            Assert.EndsWith("more (2).mp3", (await uploader.SendAsync(song, remote)).RemotePath);
        }

        var other = Local("other.mp3", 1234);
        await using (var uploader = new NasUploader(c, Password, ExistingFilePolicy.Skip))
            Assert.True((await uploader.SendAsync(other, remote)).Skipped);
        await using (var uploader = new NasUploader(c, Password, ExistingFilePolicy.Overwrite))
            Assert.Equal(new NasResult(false, remote, true), await uploader.SendAsync(other, remote));

        var session = await NasSession.OpenAsync(c, Password);
        Assert.Equal(1234, await session.SizeAsync(remote, default));
        await session.DisposeAsync();
    }

    [NasServerTheory]
    [InlineData(NasProtocol.Sftp)]
    [InlineData(NasProtocol.Ftp)]
    [InlineData(NasProtocol.Smb)]
    public async Task Several_files_upload_at_once(NasProtocol protocol)
    {
        var c = await ConnectionAsync(protocol);
        await using var uploader = new NasUploader(c, Password);
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => uploader.SendAsync(Local($"{i}.bin", 2_000_000), $"{c.Folder}/New/Deeper/same.bin")));
        Assert.All(results, r => Assert.True(r.Verified));
        Assert.Equal(4, results.Select(r => r.RemotePath).Distinct().Count());
    }

    [NasServerTheory]
    [InlineData(NasProtocol.Sftp)]
    [InlineData(NasProtocol.Ftp)]
    [InlineData(NasProtocol.Smb)]
    public async Task Canceling_cleans_up_on_the_server(NasProtocol protocol)
    {
        var c = await ConnectionAsync(protocol);
        await using var uploader = new NasUploader(c, Password);
        await uploader.TestAsync();
        using var cts = new CancellationTokenSource();
        var sending = uploader.SendAsync(Local("big.bin", 200_000_000), $"{c.Folder}/big.bin", new Report(p => { if (p.Sent > 0) cts.Cancel(); }), cts.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        Assert.False(await uploader.ExistsAsync($"{c.Folder}/big.bin"));
        var session = await NasSession.OpenAsync(c, Password);
        await AssertFolderEmptyAsync(protocol, c, session);
    }

    [NasServerTheory]
    [InlineData(NasProtocol.Sftp)]
    [InlineData(NasProtocol.Ftp)]
    [InlineData(NasProtocol.Smb)]
    public async Task Canceling_at_any_moment_is_quick_and_clean(NasProtocol protocol)
    {
        var c = await ConnectionAsync(protocol);
        await using var uploader = new NasUploader(c, Password);
        await uploader.TestAsync();
        var local = Local("big.bin", 300_000_000);
        for (var i = 0; i < 6; i++)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(5 + i * 23));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => uploader.SendAsync(local, $"{c.Folder}/big.bin", null, cts.Token));
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 8);
        }
        await AssertFolderEmptyAsync(protocol, c, await NasSession.OpenAsync(c, Password));
    }

    private static async Task AssertFolderEmptyAsync(NasProtocol protocol, NasConnection c, INasSession session)
    {
        await session.DisposeAsync();
        switch (protocol)
        {
            case NasProtocol.Sftp:
                using (var client = new Renci.SshNet.SftpClient(c.Host, c.Port, "nas", Password))
                {
                    client.Connect();
                    Assert.DoesNotContain(client.ListDirectory(c.Folder), f => f.Name is not "." and not "..");
                }
                break;
            case NasProtocol.Ftp:
                using (var client = new FluentFTP.FtpClient(c.Host, "nas", Password, c.Port))
                {
                    client.Connect();
                    Assert.Empty(client.GetListing(c.Folder, FluentFTP.FtpListOption.AllFiles));
                }
                break;
            default:
                Assert.Empty(Directory.GetFileSystemEntries($@"{c.Address}\{c.Folder}"));
                break;
        }
    }

    [NasServerTheory]
    [InlineData(NasProtocol.Sftp)]
    [InlineData(NasProtocol.Ftp)]
    public async Task Wrong_passwords_are_explained(NasProtocol protocol)
    {
        var ex = await Assert.ThrowsAsync<NasException>(async () => await NasSession.OpenAsync(await ConnectionAsync(protocol), "wrong"));
        Assert.Equal(NasProblem.SignIn, ex.Problem);
        Assert.Contains("user name or password", ex.Message);
    }

    [NasServerTheory]
    [InlineData(NasProtocol.Sftp)]
    [InlineData(NasProtocol.Ftp)]
    [InlineData(NasProtocol.Smb)]
    public async Task Read_only_folders_are_explained(NasProtocol protocol)
    {
        await using var uploader = new NasUploader(await ConnectionAsync(protocol, "readonly"), Password);
        var ex = await Assert.ThrowsAsync<NasException>(() => uploader.TestAsync());
        Assert.Equal(NasProblem.Denied, ex.Problem);
    }

    [NasServerFact]
    public async Task A_changed_host_key_is_refused()
    {
        var c = await ConnectionAsync(NasProtocol.Sftp);
        var ex = await Assert.ThrowsAsync<NasHostKeyException>(() => NasSession.OpenAsync(c with { HostKey = "SHA256:AAAA" }, Password));
        Assert.True(ex.Changed);
        Assert.Equal(c.HostKey, ex.Fingerprint);
    }

    [NasServerFact]
    public async Task Keyboard_interactive_sign_in_works()
    {
        var c = await TrustAsync(await ConnectionAsync(NasProtocol.Sftp) with { Port = 2223, HostKey = null });
        await using var uploader = new NasUploader(c, Password);
        await uploader.TestAsync();
        await Assert.ThrowsAsync<NasException>(() => NasSession.OpenAsync(c, "wrong"));
    }

    [NasServerFact]
    public async Task Private_keys_work()
    {
        var c = await ConnectionAsync(NasProtocol.Sftp) with { KeyFile = KeyFile };
        await using (var uploader = new NasUploader(c, null)) await uploader.TestAsync();
        c = c with { KeyFile = KeyFile + "-locked" };
        await using (var uploader = new NasUploader(c, "test phrase")) await uploader.TestAsync();
        Assert.Contains("needs its passphrase", (await Assert.ThrowsAsync<NasException>(() => NasSession.OpenAsync(c, null))).Message);
        Assert.Contains("can't be opened", (await Assert.ThrowsAsync<NasException>(() => NasSession.OpenAsync(c, "wrong"))).Message);
    }

    [NasServerFact]
    public async Task Missing_shares_are_explained()
    {
        var c = await ConnectionAsync(NasProtocol.Smb, "nothere");
        Assert.Contains("no shared folder named", (await Assert.ThrowsAsync<NasException>(() => NasSession.OpenAsync(c, Password))).Message);
    }

    [NasServerFact]
    public async Task A_closed_port_is_explained()
    {
        var c = await ConnectionAsync(NasProtocol.Ftp) with { Port = 2 };
        var ex = await Assert.ThrowsAsync<NasException>(() => NasSession.OpenAsync(c, Password));
        Assert.Equal(NasProblem.Unreachable, ex.Problem);
        Assert.Contains("turned on", ex.Message);
    }

    private sealed class Report(Action<NasProgress> action) : IProgress<NasProgress>
    {
        void IProgress<NasProgress>.Report(NasProgress value) => action(value);
    }
}
