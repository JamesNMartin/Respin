using Microsoft.Win32;

namespace WinConvert.Services;

public static class ExplorerMenu
{
    private const string VerbName = "Respin.Convert";
    private static readonly string[] LegacyVerbNames = ["WinConvert.Convert", "WinAudio.Convert"];
    private const string Label = "Convert with Respin";

    private static readonly string[] Targets =
    [
        @"Software\Classes\SystemFileAssociations\audio\shell",
        @"Software\Classes\SystemFileAssociations\video\shell",
        @"Software\Classes\Directory\shell",
    ];

    private static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Respin.exe");

    private static string Command => CommandFor(ExePath);

    private static string CommandFor(string program) => $"\"{program}\" \"%1\"";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{Targets[0]}\{VerbName}\command");
            return key?.GetValue(null) is string;
        }
    }

    /// <param name="program">The copy of the app to open; this one if left out.</param>
    public static void Enable(string? program = null)
    {
        program ??= ExePath;
        foreach (var target in Targets)
        {
            using var verb = Registry.CurrentUser.CreateSubKey($@"{target}\{VerbName}");
            verb.SetValue(null, Label);
            verb.SetValue("Icon", $"\"{program}\",0");
            verb.SetValue("MultiSelectModel", "Player");
            using var command = verb.CreateSubKey("command");
            command.SetValue(null, CommandFor(program));
        }
    }

    public static void Disable()
    {
        foreach (var target in Targets)
            Registry.CurrentUser.DeleteSubKeyTree($@"{target}\{VerbName}", throwOnMissingSubKey: false);
    }

    /// <summary>For uninstalling: leaves the menu alone when it belongs to another copy of the app.</summary>
    public static void DisableIfOurs()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{Targets[0]}\{VerbName}\command");
        if (string.Equals(key?.GetValue(null) as string, Command, StringComparison.OrdinalIgnoreCase)) Disable();
    }

    public static void MigrateLegacy()
    {
        foreach (var name in LegacyVerbNames)
        {
            using (var legacy = Registry.CurrentUser.OpenSubKey($@"{Targets[0]}\{name}"))
                if (legacy is null) continue;
            foreach (var target in Targets)
                Registry.CurrentUser.DeleteSubKeyTree($@"{target}\{name}", throwOnMissingSubKey: false);
            Enable();
        }
    }

    public static void RefreshPathIfMoved()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{Targets[0]}\{VerbName}\command");
        if (key?.GetValue(null) is string existing && !string.Equals(existing, Command, StringComparison.OrdinalIgnoreCase))
            Enable();
    }
}
