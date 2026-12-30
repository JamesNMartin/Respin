using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinConvert.Core;

namespace WinConvert.Services;

public sealed record InstallOptions(string Folder, bool StartMenu, bool Desktop, bool ExplorerMenu, bool SearchPath);

/// <summary>
/// Installs with the installer that Velopack makes, and then sets up what the person chose in the setup window.
/// Uninstalling removes all of it: the shortcuts by Velopack, the rest by <see cref="BeforeUninstall"/>.
/// </summary>
public static partial class Installation
{
    private static string StartMenuShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Respin.lnk");
    private static string DesktopShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Respin.lnk");

    private static string ProgramFolder(string folder) => Path.Combine(folder, "current");
    public static string Program(string folder) => Path.Combine(ProgramFolder(folder), "Respin.exe");

    /// <summary>The installed copy and its version, or null.</summary>
    public static (InstallOptions Options, string Version)? Current()
    {
        using var key = Registry.CurrentUser.OpenSubKey(InstallFolder.UninstallKey);
        if (key?.GetValue("InstallLocation") is not string folder || !InstallFolder.IsInstalled(folder)) return null;
        return (new(folder, File.Exists(StartMenuShortcut), File.Exists(DesktopShortcut), ExplorerMenu.IsEnabled,
            SearchPath.Contains(ProgramFolder(folder))), key.GetValue("DisplayVersion") as string ?? "");
    }

    /// <summary>The installer would stop these, and lose what they are converting.</summary>
    public static bool IsRunning(string folder)
    {
        var running = false;
        foreach (var process in Process.GetProcessesByName("Respin").Concat(Process.GetProcessesByName("respin-cli")))
        {
            using (process)
            {
                try { running |= process.MainModule?.FileName is { } file && InstallFolder.Contains(folder, file); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
        }
        return running;
    }

    public static async Task InstallAsync(string installer, InstallOptions options)
    {
        using (var process = Process.Start(new ProcessStartInfo(installer, ["--silent", "--installto", options.Folder]))!)
        {
            await process.WaitForExitAsync();
            if (process.ExitCode != 0 || !File.Exists(Program(options.Folder)))
                throw new IOException("Respin couldn't be installed. Check that there is enough free space and that you can save files in that folder.");
        }

        // The installer always makes the Start menu shortcut. Updates don't bring it back once it's gone.
        if (!options.StartMenu) File.Delete(StartMenuShortcut);
        if (options.Desktop) CreateShortcut(DesktopShortcut, Program(options.Folder));
        else File.Delete(DesktopShortcut);

        if (options.ExplorerMenu) ExplorerMenu.Enable(Program(options.Folder));
        else ExplorerMenu.Disable();

        if (options.SearchPath) SearchPath.Add(ProgramFolder(options.Folder));
        else SearchPath.Remove(ProgramFolder(options.Folder));
    }

    /// <summary>Runs in the installed copy.</summary>
    public static void BeforeUninstall()
    {
        ExplorerMenu.DisableIfOurs();
        SearchPath.Remove(AppContext.BaseDirectory);
    }

    private static void CreateShortcut(string file, string program)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        var link = shell.CreateShortcut(file);
        link.TargetPath = program;
        link.WorkingDirectory = Path.GetDirectoryName(program);
        link.Save();
    }
}

/// <summary>The folders in this user's PATH, where a command line looks for respin-cli.</summary>
public static partial class SearchPath
{
    private static string Trim(string folder) => Path.TrimEndingDirectorySeparator(folder.Trim());

    private static bool Same(string a, string b) => Trim(a).Equals(Trim(b), StringComparison.OrdinalIgnoreCase);

    private static string[] Read(RegistryKey? key) =>
        (key?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);

    public static bool Contains(string folder)
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        return Read(key).Any(f => Same(f, folder));
    }

    public static void Add(string folder)
    {
        if (!Contains(folder)) Write(folders => [.. folders, Trim(folder)]);
    }

    public static void Remove(string folder)
    {
        if (Contains(folder)) Write(folders => [.. folders.Where(f => !Same(f, folder))]);
    }

    private static void Write(Func<string[], string[]> change)
    {
        using (var key = Registry.CurrentUser.CreateSubKey("Environment"))
        {
            var kind = key.GetValueNames().Contains("Path", StringComparer.OrdinalIgnoreCase) ? key.GetValueKind("Path") : RegistryValueKind.ExpandString;
            key.SetValue("Path", string.Join(';', change(Read(key))), kind);
        }
        // Tells Explorer, so that new command lines have it without signing in again.
        const int settingChange = 0x1A, abortIfHung = 2;
        SendMessageTimeoutW(0xFFFF, settingChange, 0, "Environment", abortIfHung, 2000, out _);
    }

    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeoutW(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);
}
