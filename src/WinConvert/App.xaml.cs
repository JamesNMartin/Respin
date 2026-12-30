using Microsoft.UI.Xaml;

namespace WinConvert;

public partial class App : Application
{
    private static MainWindow? _window;
    private static SetupWindow? _setup;
    private static readonly List<string> Pending = [];

    /// <summary>Set when the setup program started the app to show the setup window.</summary>
    public static string? SetupInstaller { get; set; }

    public static int ExitCode { get; private set; }

    public App() => InitializeComponent();

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (SetupInstaller is { } installer)
        {
            var setup = _setup = new SetupWindow(installer);
            setup.Closed += (_, _) => ExitCode = setup.ExitCode;
            setup.Activate();
            return;
        }
        _window = new MainWindow();
        _window.Activate();
        List<string> early;
        lock (Pending) { early = [.. Pending]; Pending.Clear(); }
        await _window.AddFromCommandLineAsync(CommandLine.Existing(Environment.GetCommandLineArgs().Skip(1)).Concat(early).ToList());
    }

    public static void ForwardActivation(IReadOnlyList<string> paths)
    {
        var window = _window;
        if (window is null)
        {
            lock (Pending) Pending.AddRange(paths);
            return;
        }
        window.DispatcherQueue.TryEnqueue(async () =>
        {
            window.BringToFront();
            await window.AddFromCommandLineAsync(paths);
        });
    }
}
