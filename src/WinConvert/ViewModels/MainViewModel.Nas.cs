using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WinConvert.Core;
using WinConvert.Core.Nas;

namespace WinConvert.ViewModels;

public sealed partial class MainViewModel
{
    private readonly NasStore _nasStore = new(Environment.GetEnvironmentVariable("WINCONVERT_NAS"));
    private readonly INasSecrets _nasSecrets = new WindowsNasSecrets();
    private NasRun? _nasRun;

    public ObservableCollection<NasConnection> NasConnections { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNasOptions))]
    public partial bool SendToNas { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedNas), nameof(ShowNasWarning), nameof(NasSummary))]
    public partial int SelectedNasIndex { get; set; } = -1;

    [ObservableProperty]
    public partial bool DeleteAfterSending { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSendStatus))]
    public partial string SendStatus { get; set; } = "";

    public static Microsoft.UI.Xaml.Visibility VisibleWhenNot(bool value) =>
        value ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    public bool HasSendStatus => SendStatus.Length > 0;
    public NasConnection? SelectedNas => NasConnections.ElementAtOrDefault(SelectedNasIndex);
    public bool HasNas => NasConnections.Count > 0;
    public bool ShowNasOptions => SendToNas && HasNas;
    public bool ShowNasWarning => SelectedNas?.Protocol == NasProtocol.Ftp;
    public bool IsSending => _nasRun is not null;
    public int NotSentCount => Items.Count(i => i.State == ItemState.NotSent);
    public bool CanSendAgain => !IsBusy && HasNas && NotSentCount > 0;
    public string SendAgainText => NotSentCount == 1 ? "Send 1 file again" : $"Send {NotSentCount} files again";

    public string NasSummary
    {
        get
        {
            if (SelectedNas is not { } nas) return "";
            return $"Music goes in {NasOrganizer.Example(nas.MusicPattern)}, TV shows in {NasOrganizer.Example(nas.ShowPattern)}, and other videos in {NasOrganizer.Example(nas.VideoPattern)}.";
        }
    }

    private void LoadNas()
    {
        ReloadNas(_settings.NasId);
        SendToNas = _settings.SendToNas && HasNas;
        DeleteAfterSending = _settings.DeleteAfterSending;
    }

    private bool _sendingOnly;

    private void SaveNasSettings()
    {
        _settings.SendToNas = SendToNas;
        _settings.NasId = SelectedNas?.Id;
        _settings.DeleteAfterSending = DeleteAfterSending;
    }

    private void ReloadNas(string? selectId)
    {
        NasConnections.Clear();
        foreach (var nas in _nasStore.Load()) NasConnections.Add(nas);
        SelectedNasIndex = -1;
        SelectedNasIndex = NasConnections.Count == 0 ? -1 : Math.Max(0, NasConnections.ToList().FindIndex(n => n.Id == selectId));
        if (!HasNas) SendToNas = false;
        OnPropertyChanged(nameof(HasNas));
        OnPropertyChanged(nameof(ShowNasOptions));
        RaiseNasChanged();
    }

    private void RaiseNasChanged()
    {
        OnPropertyChanged(nameof(NotSentCount));
        OnPropertyChanged(nameof(CanSendAgain));
        OnPropertyChanged(nameof(SendAgainText));
    }

    public bool NasNameTaken(string name, string id) =>
        NasConnections.Any(n => n.Id != id && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));

    public string? NasSecret(NasConnection nas) => _nasSecrets.Read(nas.Id);

    public void SaveNas(NasConnection nas, string secret)
    {
        var isNew = NasConnections.All(n => n.Id != nas.Id);
        _nasSecrets.Write(nas.Id, nas.UserName, secret);
        _nasStore.Upsert(nas);
        ReloadNas(isNew ? nas.Id : SelectedNas?.Id);
        StatusMessage = $"Saved \"{nas.Name}\".";
    }

    public void RemoveNas(NasConnection nas)
    {
        try
        {
            _nasStore.Delete(nas.Id);
            _nasSecrets.Delete(nas.Id);
            ReloadNas(SelectedNas?.Id);
            StatusMessage = $"Removed \"{nas.Name}\". Nothing on it was changed.";
        }
        catch (Exception ex) when (ex is NasException or IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Couldn't remove \"{nas.Name}\": {ex.Message}";
        }
    }

    public static async Task<NasTestResult> TestNasAsync(NasConnection nas, string secret, CancellationToken ct) =>
        await Task.Run(async () =>
        {
            await using var uploader = new NasUploader(nas, secret);
            return await uploader.TestAsync(ct);
        }, ct);

    private sealed class NasRun(NasConnection nas, NasUploader uploader, bool deleteLocal, bool afterConverting)
    {
        public bool AfterConverting { get; } = afterConverting;
        public NasConnection Nas { get; } = nas;
        public NasUploader Uploader { get; } = uploader;
        public bool DeleteLocal { get; } = deleteLocal;
        public SemaphoreSlim Gate { get; } = new(NasUploader.DefaultParallel);
    }

    private async Task<NasRun?> StartNasRunAsync(bool afterConverting, CancellationToken ct)
    {
        if (SelectedNas is not { } nas) return null;
        StatusMessage = $"Connecting to {nas.Name}…";
        var uploader = new NasUploader(nas, NasSecret(nas), (ExistingFilePolicy)Math.Max(0, ExistingPolicyIndex));
        try
        {
            await Task.Run(() => uploader.ConnectAsync(ct), ct);
            return new NasRun(nas, uploader, DeleteAfterSending, afterConverting);
        }
        catch
        {
            await uploader.DisposeAsync();
            throw;
        }
    }

    private async Task EndNasRunAsync()
    {
        if (_nasRun is not { } run) return;
        _nasRun = null;
        SendStatus = "";
        await Task.Run(() => run.Uploader.DisposeAsync().AsTask());
    }

    private async Task<bool> IsOnNasAsync(ConversionItem item, string output, bool isVideo, CancellationToken ct)
    {
        item.ConvertedAsVideo = isVideo;
        if (_nasRun is not { } run || ExistingPolicyIndex != (int)ExistingFilePolicy.Skip) return false;
        var remote = NasOrganizer.RemotePath(run.Nas, output, isVideo, item.Info?.Tags);
        try
        {
            if (!await Task.Run(() => run.Uploader.ExistsAsync(remote, ct), ct)) return false;
        }
        catch (NasException)
        {
            return false;
        }
        item.Details = $"Skipped: {Path.GetFileName(output)} is already on {run.Nas.Name}";
        item.State = ItemState.Skipped;
        return true;
    }

    private async Task SendAsync(ConversionItem item, CancellationToken ct)
    {
        if (_nasRun is not { } run || item.State != ItemState.WaitingToSend || item.OutputPath is not { } output) return;
        var converted = item.Details;
        item.Progress = 0;
        try
        {
            await run.Gate.WaitAsync(ct);
            try
            {
                item.State = ItemState.Sending;
                var progress = new Progress<NasProgress>(p =>
                {
                    if (item.State != ItemState.Sending) return;
                    item.Progress = p.Fraction * 100;
                    item.SendSpeed = p.BytesPerSecond;
                    item.Details = $"Sending to {run.Nas.Name} · {ConversionItem.FormatSize(p.Sent)} of {ConversionItem.FormatSize(p.Total)}" +
                                   (p.SpeedText.Length > 0 ? $" · {p.SpeedText}" : "");
                    UpdateOverallProgress();
                    UpdateSendStatus();
                });
                var remote = NasOrganizer.RemotePath(run.Nas, output, item.ConvertedAsVideo, item.Info?.Tags);
                var size = new FileInfo(output).Length;
                var result = await Task.Run(() => run.Uploader.SendAsync(output, remote, progress, ct), ct);
                item.Details = result.Skipped
                    ? $"{converted} · already on {run.Nas.Name}, so it wasn't sent"
                    : $"Sent to {run.Nas.Name} · {NasUploader.InsideFolder(run.Nas, result.RemotePath)} · {ConversionItem.FormatSize(size)}";
                if (run.DeleteLocal && result.Verified)
                {
                    try
                    {
                        File.Delete(output);
                        item.OutputPath = null;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        item.Error = $"The copy on this PC couldn't be deleted: {ex.Message}";
                    }
                }
                item.State = ItemState.Done;
            }
            finally
            {
                run.Gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            NotSent("Sending was canceled. The converted file is still on this PC.");
        }
        catch (FileNotFoundException)
        {
            NotSent("The converted file isn't on this PC anymore, so it couldn't be sent.");
        }
        catch (Exception ex)
        {
            NotSent($"{ex.Message} The converted file is still on this PC.");
        }
        item.SendSpeed = 0;
        UpdateOverallProgress();
        UpdateSendStatus();

        void NotSent(string why)
        {
            item.Details = converted;
            item.Error = why;
            item.State = ItemState.NotSent;
        }
    }

    private void UpdateSendStatus()
    {
        if (_nasRun is not { } run)
        {
            SendStatus = "";
            return;
        }
        var sending = _batch.Where(i => i.State == ItemState.Sending).ToList();
        var waiting = _batch.Count(i => i.State == ItemState.WaitingToSend);
        if (sending.Count == 0)
        {
            SendStatus = "";
            return;
        }
        if (run.AfterConverting && _batch.All(i => i.State is not (ItemState.Ready or ItemState.Queued or ItemState.Converting)))
            StatusMessage = "Everything is converted. Finishing the uploads…";
        var speed = NasProgress.SpeedOf(sending.Sum(i => i.SendSpeed));
        SendStatus = $"Sending {(sending.Count == 1 ? "1 file" : $"{sending.Count} files")} to {run.Nas.Name}" +
                     (speed.Length > 0 ? $" · {speed}" : "") + (waiting > 0 ? $" · {waiting} waiting" : "");
    }

    public Task SendAllAgainAsync() => SendAgainAsync(Items.Where(i => i.State == ItemState.NotSent).ToList());

    public async Task SendAgainAsync(List<ConversionItem> items)
    {
        if (IsBusy || items.Count == 0) return;
        if (SelectedNas is null)
        {
            StatusMessage = "Set up a NAS first.";
            return;
        }
        SaveSettings();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        OverallProgress = 0;
        _sendingOnly = true;
        IsBusy = true;
        try
        {
            _nasRun = await StartNasRunAsync(afterConverting: false, ct);
            var name = _nasRun!.Nas.Name;
            _batch = items;
            StatusMessage = $"Sending to {name}…";
            foreach (var item in items)
            {
                item.Error = null;
                item.Progress = 0;
                item.State = ItemState.WaitingToSend;
            }
            UpdateOverallProgress();
            await Task.WhenAll(items.Select(i => SendAsync(i, ct)));
            var sent = items.Count(i => i.State == ItemState.Done);
            StatusMessage = $"Sent {sent} of {items.Count} file{(items.Count == 1 ? "" : "s")} to {name}.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Canceled.";
        }
        catch (NasException ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            await EndNasRunAsync();
            _sendingOnly = false;
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
            RaiseNasChanged();
        }
    }

    public async Task StopSendingAsync(TimeSpan patience)
    {
        Cancel();
        var until = DateTime.UtcNow + patience;
        while (IsBusy && DateTime.UtcNow < until) await Task.Delay(50);
    }
}
