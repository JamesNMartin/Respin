using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinConvert.Core.Nas;

[JsonConverter(typeof(JsonStringEnumConverter<NasProtocol>))]
public enum NasProtocol
{
    Smb,
    Sftp,
    Ftp,
}

public sealed record NasConnection
{
    public const string DefaultMusicPattern = @"Music\{albumartist}\{album}";
    public const string DefaultShowPattern = @"TV Shows\{show}\Season {season:00}";
    public const string DefaultVideoPattern = "Videos";

    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    public NasProtocol Protocol { get; init; }
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public string UserName { get; init; } = "";
    public string Share { get; init; } = "";
    public string Folder { get; init; } = "";
    public string? KeyFile { get; init; }
    public string? HostKey { get; init; }
    public bool InsecureAccepted { get; init; }
    public string MusicPattern { get; init; } = DefaultMusicPattern;
    public string ShowPattern { get; init; } = DefaultShowPattern;
    public string VideoPattern { get; init; } = DefaultVideoPattern;

    [JsonIgnore]
    public bool UsesKeyFile => Protocol == NasProtocol.Sftp && !string.IsNullOrWhiteSpace(KeyFile);

    [JsonIgnore]
    public int EffectivePort => Port > 0 ? Port : DefaultPort(Protocol);

    [JsonIgnore]
    public string Address => Protocol switch
    {
        NasProtocol.Smb => $@"\\{Host}\{Share}",
        NasProtocol.Sftp => $"sftp://{Host}{(EffectivePort == 22 ? "" : $":{EffectivePort}")}",
        _ => $"ftp://{Host}{(EffectivePort == 21 ? "" : $":{EffectivePort}")}",
    };

    public static int DefaultPort(NasProtocol protocol) => protocol switch
    {
        NasProtocol.Sftp => 22,
        NasProtocol.Ftp => 21,
        _ => 445,
    };

    public static string ProtocolName(NasProtocol protocol) => protocol switch
    {
        NasProtocol.Smb => "SMB (Windows file sharing)",
        NasProtocol.Sftp => "SFTP",
        _ => "FTP (not secure)",
    };

    public const string InsecureWarning =
        "FTP isn't secure. Your user name, password and files are sent without encryption, so anyone on the network can read them. " +
        "Use SFTP or SMB if your NAS supports them.";

    public NasConnection Normalize()
    {
        var host = Host.Trim();
        var share = Share.Trim().Trim('\\', '/');
        var folder = Folder.Trim();
        var port = Port;

        foreach (var scheme in new[] { "smb://", "sftp://", "ftp://" })
            if (host.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) host = host[scheme.Length..];
        var parts = host.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0) host = parts[0];
        if (parts.Length > 1)
        {
            var rest = parts.Skip(1).ToList();
            if (Protocol == NasProtocol.Smb && share.Length == 0)
            {
                share = rest[0];
                rest.RemoveAt(0);
            }
            if (folder.Length == 0 && rest.Count > 0) folder = (Protocol == NasProtocol.Smb ? "" : "/") + string.Join('/', rest);
        }
        if (host.Count(c => c == ':') == 1 && int.TryParse(host[(host.IndexOf(':') + 1)..], out var inline))
        {
            if (port == 0) port = inline;
            host = host[..host.IndexOf(':')];
        }
        if (Protocol == NasProtocol.Smb && share.IndexOfAny(['\\', '/']) is var cut and > 0)
        {
            folder = share[(cut + 1)..] + (folder.Length > 0 ? "/" + folder : "");
            share = share[..cut];
        }

        var rooted = Protocol != NasProtocol.Smb && folder.StartsWith('/');
        folder = (rooted ? "/" : "") + string.Join('/', folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return this with
        {
            Name = Name.Trim(),
            Host = host.Trim('[', ']'),
            Port = port == DefaultPort(Protocol) || Protocol == NasProtocol.Smb ? 0 : port,
            UserName = UserName.Trim(),
            Share = Protocol == NasProtocol.Smb ? share : "",
            Folder = folder,
            KeyFile = Protocol == NasProtocol.Sftp && !string.IsNullOrWhiteSpace(KeyFile) ? KeyFile.Trim().Trim('"') : null,
            HostKey = Protocol == NasProtocol.Sftp ? HostKey : null,
            InsecureAccepted = Protocol == NasProtocol.Ftp && InsecureAccepted,
            MusicPattern = MusicPattern.Trim(),
            ShowPattern = ShowPattern.Trim(),
            VideoPattern = VideoPattern.Trim(),
        };
    }

    public string? Validate()
    {
        if (Name.Length == 0) return "Give this connection a name.";
        if (Host.Length == 0) return "Enter the NAS's name or IP address.";
        if (Host.Any(c => char.IsWhiteSpace(c) || "\\/?*\"<>|@".Contains(c))) return "That NAS name or address isn't valid.";
        if (Protocol == NasProtocol.Smb && Share.Length == 0) return "Enter the name of the shared folder on the NAS.";
        if (Port is < 0 or > 65535) return "The port must be between 1 and 65535.";
        if (Protocol != NasProtocol.Smb && UserName.Length == 0) return "Enter a user name.";
        if (new[] { Name, Host, UserName, Share, Folder }.Any(v => v.Any(char.IsControl))) return "Names and folders can't contain control characters.";
        if (Folder.Split('/').Any(s => s is "." or "..")) return "The folder can't contain \".\" or \"..\".";
        if (Protocol == NasProtocol.Smb && (Share + Folder).IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0) return "The folder has characters Windows can't use.";
        if (UsesKeyFile && !File.Exists(KeyFile)) return "The private key file doesn't exist.";
        if (Protocol == NasProtocol.Ftp && !InsecureAccepted) return "FTP isn't secure. Confirm that you understand before using it.";
        foreach (var (label, pattern) in new[] { ("Music", MusicPattern), ("TV shows", ShowPattern), ("Videos", VideoPattern) })
            if (NasOrganizer.Validate(pattern) is { } error) return $"{label} folder: {error}";
        return null;
    }

    public bool SameServer(NasConnection other) =>
        Protocol == other.Protocol && string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase) && EffectivePort == other.EffectivePort;
}

public sealed class NasStore(string? filePath = null)
{
    public static string DefaultPath => Path.Combine(AppDataFolder.Path, "nas.json");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string FilePath { get; } = string.IsNullOrWhiteSpace(filePath) ? DefaultPath : filePath;

    public List<NasConnection> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return (JsonSerializer.Deserialize<List<NasConnection>>(File.ReadAllText(FilePath), Json) ?? [])
                    .Where(c => c is { Id.Length: > 0, Name.Length: > 0, Host.Length: > 0 })
                    .ToList();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return [];
    }

    public NasConnection? Find(string name) =>
        Load().FirstOrDefault(c => string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public void Upsert(NasConnection connection)
    {
        var all = Load().Where(c => c.Id != connection.Id && !string.Equals(c.Name, connection.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        all.Add(connection);
        Save(all);
    }

    public bool Delete(string id)
    {
        var all = Load();
        if (all.RemoveAll(c => c.Id == id) == 0) return false;
        Save(all);
        return true;
    }

    private void Save(List<NasConnection> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(all.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), Json));
        File.Move(temp, FilePath, overwrite: true);
    }
}
