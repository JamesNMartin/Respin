using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Windows.Storage.Pickers;
using Windows.Graphics;
using WinConvert.Core;
using WinConvert.Services;

namespace WinConvert;

/// <summary>Installs or updates Respin. The setup program unpacks the app and starts it with this window.</summary>
public sealed partial class SetupWindow : Window
{
    private const int ContentWidth = 580;

    private readonly string _installer;
    private readonly bool _updating;
    private bool _working;

    /// <summary>The process exit code: 0 once installed.</summary>
    public int ExitCode { get; private set; } = 1;

    private string? _installedTo;

    public SetupWindow(string installer)
    {
        InitializeComponent();
        _installer = installer;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(SetupTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "WinConvert.ico"));
        var presenter = OverlappedPresenter.CreateForDialog();
        presenter.IsMinimizable = true;
        AppWindow.SetPresenter(presenter);

        var current = Installation.Current();
        _updating = current is not null;
        var options = current?.Options ?? new InstallOptions(InstallFolder.Default, StartMenu: true, Desktop: false, ExplorerMenu.IsEnabled, SearchPath: false);
        FolderBox.Text = options.Folder;
        // The installed copy is replaced where it is.
        FolderBox.IsReadOnly = _updating;
        BrowseButton.IsEnabled = !_updating;
        StartMenuSwitch.IsOn = options.StartMenu;
        DesktopSwitch.IsOn = options.Desktop;
        ExplorerSwitch.IsOn = options.ExplorerMenu;
        SearchPathSwitch.IsOn = options.SearchPath;

        var same = current?.Version == Program.Version;
        Heading.Text = !_updating ? "Install Respin" : same ? "Reinstall Respin" : "Update Respin";
        Note.Text = !_updating ? $"Version {Program.Version}. It's installed for you only, so no administrator is needed."
            : same ? $"Version {Program.Version} is already installed. Your settings and presets stay."
            : $"This replaces version {current!.Value.Version} with {Program.Version}. Your settings and presets stay.";
        AcceptButton.Content = !_updating ? "Install" : same ? "Reinstall" : "Update";

        AppWindow.Closing += (_, e) => e.Cancel = _working;
        Fit(center: true);
        Root.Loaded += (_, _) =>
        {
            Fit(center: true);
            AcceptButton.Focus(FocusState.Programmatic);
        };
    }

    private async void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (_working) return;
        if (_installedTo is { } folder)
        {
            try { Process.Start(new ProcessStartInfo(Installation.Program(folder)) { WorkingDirectory = folder })?.Dispose(); }
            catch (Win32Exception ex) { Report(ex.Message); return; }
            Close();
            return;
        }

        var options = new InstallOptions(FolderBox.Text.Trim(), StartMenuSwitch.IsOn, DesktopSwitch.IsOn, ExplorerSwitch.IsOn, SearchPathSwitch.IsOn);
        Report(InstallFolder.Problem(options.Folder)
            ?? (Installation.IsRunning(options.Folder) ? "Respin is running. Close it and try again." : null));
        if (ProblemBar.IsOpen) return;

        Working(true);
        try
        {
            await Installation.InstallAsync(_installer, options);
            _installedTo = options.Folder;
            ExitCode = 0;
            Heading.Text = _updating ? "Respin is updated" : "Respin is installed";
            Note.Text = $"Version {Program.Version} is ready to use.";
            OptionsPanel.Visibility = Visibility.Collapsed;
            AcceptButton.Content = "Open Respin";
            CancelButton.Content = "Close";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or COMException or System.Security.SecurityException)
        {
            Report(ex.Message);
        }
        finally
        {
            Working(false);
        }
    }

    private void Working(bool on)
    {
        _working = on;
        Progress.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        OptionsPanel.Opacity = on ? 0.5 : 1;
        OptionsPanel.IsHitTestVisible = !on;
        AcceptButton.IsEnabled = CancelButton.IsEnabled = !on;
        Fit();
    }

    private void Report(string? problem)
    {
        ProblemBar.Message = problem ?? "";
        ProblemBar.IsOpen = problem is not null;
        ProblemBar.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        Fit();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_working) Close();
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picked = await new FolderPicker(AppWindow.Id) { CommitButtonText = "Select folder" }.PickSingleFolderAsync();
            if (picked is null) return;
            FolderBox.Text = InstallFolder.Suggest(picked.Path);
            Report(null);
        }
        catch (Exception ex)
        {
            Report($"Couldn't open the folder picker: {ex.Message}");
        }
    }

    /// <summary>Makes the window as tall as its content.</summary>
    private void Fit(bool center = false)
    {
        var scale = Root.XamlRoot?.RasterizationScale ?? 1;
        Root.Measure(new Windows.Foundation.Size(ContentWidth, 2000));
        var height = Root.DesiredSize.Height > 100 ? Root.DesiredSize.Height : 520;
        AppWindow.ResizeClient(new SizeInt32((int)(ContentWidth * scale), (int)Math.Ceiling(height * scale)));
        if (!center) return;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(area.X + Math.Max(0, (area.Width - size.Width) / 2), area.Y + Math.Max(0, (area.Height - size.Height) / 2)));
    }
}
