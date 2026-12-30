using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinConvert.Core;

namespace WinConvert.Setup;

/// <summary>
/// Unpacks the app into a temporary folder, lets it show its setup window from there, and cleans up. With --silent it
/// installs without a window.
/// </summary>
internal static partial class Program
{
    private const string AppFolder = "lib/app/";

    private static int Main(string[] args)
    {
        var silent = args.Any(a => a is "--silent" or "-s" || a.Equals("/silent", StringComparison.OrdinalIgnoreCase));
        var temp = "";
        try
        {
            temp = Directory.CreateTempSubdirectory("Respin-Setup-").FullName;
            var installer = Path.Combine(temp, "installer.exe");
            using (var payload = typeof(Program).Assembly.GetManifestResourceStream("installer.exe")
                ?? throw new InvalidDataException("This setup program was built without its content. Use build/package.ps1."))
            using (var file = File.Create(installer))
                payload.CopyTo(file);
            return silent ? InstallSilently(installer, args) : ShowWindow(temp, installer);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            // Nothing of WinUI is available before the app is unpacked.
            if (!silent) _ = MessageBox(0, ex.Message, "Respin Setup", 0x10);
            return 1;
        }
        finally
        {
            // Files stay in use for a moment after the app ends.
            for (var i = 0; i < 20 && Directory.Exists(temp); i++)
                try { Directory.Delete(temp, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(300); }
        }
    }

    private static int ShowWindow(string temp, string installer)
    {
        // The package with the app is the last part of the installer.
        var length = long.Parse(typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .First(a => a.Key == "PackageLength").Value!, CultureInfo.InvariantCulture);
        var package = Path.Combine(temp, "package.zip");
        using (var from = File.OpenRead(installer))
        using (var to = File.Create(package))
        {
            from.Seek(-length, SeekOrigin.End);
            from.CopyTo(to);
        }

        var app = Path.Combine(temp, "app");
        using (var archive = ZipFile.OpenRead(package))
        {
            foreach (var entry in archive.Entries)
            {
                // The setup window converts nothing, and FFmpeg is the largest part.
                if (!entry.FullName.StartsWith(AppFolder, StringComparison.Ordinal) || entry.Name.Length == 0
                    || entry.FullName.StartsWith(AppFolder + "ffmpeg/", StringComparison.OrdinalIgnoreCase)) continue;
                var target = Path.GetFullPath(Path.Combine(app, Uri.UnescapeDataString(entry.FullName[AppFolder.Length..])));
                if (!InstallFolder.Contains(app, target)) throw new InvalidDataException("The setup program is damaged. Download it again.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target);
            }
        }
        File.Delete(package);
        return Run(Path.Combine(app, "Respin.exe"), "--setup", installer);
    }

    private static int InstallSilently(string installer, string[] args)
    {
        var folder = Folder(args) ?? Installed() ?? InstallFolder.Default;
        if (InstallFolder.Problem(folder) is not null) return 1;
        return Run(installer, "--silent", "--installto", folder);
    }

    /// <summary>The folder after --installto, or in /folder=.</summary>
    private static string? Folder(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--installto" or "-t") return i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : "";
            foreach (var prefix in new[] { "--installto=", "/folder=" })
                if (args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(args[i][prefix.Length..]);
        }
        return null;
    }

    private static string? Installed()
    {
        using var key = Registry.CurrentUser.OpenSubKey(InstallFolder.UninstallKey);
        return key?.GetValue("InstallLocation") is string folder && InstallFolder.IsInstalled(folder) ? folder : null;
    }

    private static int Run(string program, params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(program, args) { WorkingDirectory = Path.GetDirectoryName(program)! })!;
        process.WaitForExit();
        return process.ExitCode;
    }

    [LibraryImport("user32", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string title, uint type);
}
