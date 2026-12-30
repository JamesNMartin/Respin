namespace WinConvert.Core;

/// <summary>
/// Where Setup may install. The installer empties a folder it installs over, and uninstalling removes everything in it,
/// so it must never be a folder that holds something else. The setup program compiles this file in too.
/// </summary>
public static class InstallFolder
{
    /// <summary>The package id in build/package.ps1. It names the default folder and the entry in Windows' list of apps.</summary>
    public const string PackageId = "JamesNMartin.Respin";

    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + PackageId;

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string Default => Path.Combine(Local, PackageId);

    public static bool IsInstalled(string folder)
    {
        try
        {
            return File.Exists(Path.Combine(folder, "Update.exe"))
                && File.ReadAllText(Path.Combine(folder, "current", "sq.version")).Contains($"<id>{PackageId}</id>", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Why the folder can't be used, or null when it can.</summary>
    public static string? Problem(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) return @"Enter the full path of a folder, such as D:\Apps\Respin.";
        string path;
        try { path = Normalize(folder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return "That isn't a valid folder."; }

        if (Same(path, Normalize(Path.GetPathRoot(path)!))) return "Choose a folder, not a whole drive.";
        var settings = Normalize(Path.Combine(Local, "Respin"));
        if (Same(path, settings) || Inside(path, settings) || Inside(settings, path)) return "Respin keeps its settings there. Choose another folder.";
        if (File.Exists(path)) return "That is a file. Choose a folder.";
        if (Same(path, Normalize(Default)) || IsInstalled(path)) return null;
        try
        {
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                return "That folder has other files in it. Choose an empty or a new one.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"That folder can't be used: {ex.Message}"; }
        return null;
    }

    /// <summary>For a folder picked in a dialog: the folder itself if it can be used, otherwise one named Respin in it.</summary>
    public static string Suggest(string picked) => Problem(picked) is null ? picked : Path.Combine(picked, "Respin");

    public static bool Contains(string folder, string path) => Inside(Normalize(folder), Normalize(path));

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static bool Inside(string folder, string path) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
