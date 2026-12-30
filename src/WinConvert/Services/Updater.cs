using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace WinConvert.Services;

/// <summary>Finds and installs new versions from the GitHub releases. Only copies made by Setup or the portable zip can update.</summary>
public sealed class Updater
{
    /// <summary>The repository that built this copy; see RepositoryUrl in Directory.Build.props.</summary>
    private static readonly string Repository = typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .First(a => a.Key == "UpdateRepository").Value!;

    private readonly UpdateManager _manager = Environment.GetEnvironmentVariable("RESPIN_UPDATES") is { Length: > 0 } folder
        ? new(new SimpleFileSource(new DirectoryInfo(folder)))
        : new(new GithubSource(Repository, accessToken: null, prerelease: false));

    public bool IsSupported => _manager.IsInstalled;

    public Task<UpdateInfo?> CheckAsync() => _manager.CheckForUpdatesAsync();

    public Task DownloadAsync(UpdateInfo update, Action<int> progress) => _manager.DownloadUpdatesAsync(update, progress);

    /// <summary>Starts the installer, which waits for this process to end, replaces the app and opens it again.</summary>
    public void InstallAfterExit(UpdateInfo update) => _manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: false, restart: true);

    /// <summary>The installer stops every program in the app's folder, so a conversion on the command line would be lost.</summary>
    public static bool IsCommandLineRunning()
    {
        var cli = Path.Combine(AppContext.BaseDirectory, "respin-cli.exe");
        foreach (var process in Process.GetProcessesByName("respin-cli"))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, cli, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
        }
        return false;
    }
}
