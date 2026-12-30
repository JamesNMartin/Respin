using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Velopack;
using WinConvert.Services;

namespace WinConvert.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Updater _updater = new();
    private UpdateInfo? _update;
    private bool _updateDownloaded;

    /// <summary>Closes the window so the installer can replace the app.</summary>
    public Action? CloseForUpdate { get; set; }

    public bool CanUpdateApp => _updater.IsSupported;

    [ObservableProperty]
    public partial bool CheckUpdatesOnStart { get; set; }

    [ObservableProperty]
    public partial bool IsUpdateAvailable { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate), nameof(CanCheckForUpdates))]
    public partial bool IsUpdating { get; set; }

    [ObservableProperty]
    public partial string UpdateTitle { get; set; } = "";

    [ObservableProperty]
    public partial string UpdateMessage { get; set; } = "";

    [ObservableProperty]
    public partial string UpdateButtonText { get; set; } = "Update now";

    [ObservableProperty]
    public partial string UpdateStatus { get; set; } = "";

    public bool CanInstallUpdate => !IsUpdating && !IsBusy;
    public bool CanCheckForUpdates => !IsUpdating;

    partial void OnCheckUpdatesOnStartChanged(bool value)
    {
        if (_loading) return;
        _settings.CheckForUpdates = value;
        SettingsStore.Save(_settings);
    }

    /// <param name="quiet">On start: says nothing when there is no update or no connection.</param>
    public async Task CheckForUpdatesAsync(bool quiet)
    {
        if (!CanUpdateApp || IsUpdating || quiet && !CheckUpdatesOnStart) return;
        IsUpdating = true;
        if (!quiet) UpdateStatus = "Checking…";
        try
        {
            var found = await Task.Run(_updater.CheckAsync);
            if (found is null)
            {
                if (!quiet) UpdateStatus = "You have the newest version.";
                return;
            }
            if (_update?.TargetFullRelease.Version != found.TargetFullRelease.Version) _updateDownloaded = false;
            _update = found;
            var version = found.TargetFullRelease.Version;
            UpdateTitle = $"WinConvert {version} is available";
            UpdateMessage = "Updating restarts WinConvert and clears the list of files. Your settings and presets stay.";
            UpdateButtonText = _updateDownloaded ? "Restart to update" : "Update now";
            UpdateStatus = $"Version {version} is available.";
            IsUpdateAvailable = true;
        }
        catch (Exception ex)
        {
            if (!quiet) UpdateStatus = $"Couldn't check for updates: {ex.Message}";
        }
        finally
        {
            IsUpdating = false;
        }
    }

    public async Task InstallUpdateAsync()
    {
        if (_update is not { } update || !CanInstallUpdate) return;
        IsUpdating = true;
        try
        {
            if (!_updateDownloaded)
            {
                var ui = DispatcherQueue.GetForCurrentThread();
                UpdateMessage = "Downloading…";
                await Task.Run(() => _updater.DownloadAsync(update, percent => ui.TryEnqueue(() =>
                {
                    if (IsUpdating && !_updateDownloaded) UpdateMessage = $"Downloading… {percent}%";
                })));
                _updateDownloaded = true;
                UpdateButtonText = "Restart to update";
            }
            // A conversion can be started during the download.
            if (IsBusy || Updater.IsCommandLineRunning())
            {
                UpdateMessage = "The update is ready. Restart when your conversions have finished.";
                return;
            }
            UpdateMessage = "Restarting…";
            _updater.InstallAfterExit(update);
            CloseForUpdate?.Invoke();
        }
        catch (Exception ex)
        {
            UpdateMessage = $"Couldn't update: {ex.Message}";
        }
        finally
        {
            IsUpdating = false;
        }
    }
}
