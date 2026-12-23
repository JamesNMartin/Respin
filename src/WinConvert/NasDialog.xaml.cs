using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using WinConvert.Core.Nas;
using WinConvert.ViewModels;

namespace WinConvert;

public sealed partial class NasDialog : ContentDialog
{
    private readonly MainViewModel _viewModel;
    private readonly AppWindow _window;
    private readonly NasConnection _original;
    private readonly string? _savedSecret;
    private readonly bool _isNew;
    private CancellationTokenSource? _cts;
    private string? _hostKey;
    private string? _offeredKey;
    private bool _saveAfterTrust;
    private bool _saveAnyway;
    private bool _finished;
    private readonly bool _ready;

    public NasDialog(MainViewModel viewModel, AppWindow window, NasConnection? existing)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _window = window;
        _isNew = existing is null;
        _original = existing ?? new NasConnection();
        _hostKey = _original.HostKey;
        if (!_isNew) _savedSecret = viewModel.NasSecret(_original);

        Title = _isNew ? "Add a NAS" : "Edit NAS";
        InsecureBar.Message = NasConnection.InsecureWarning.Replace("FTP isn't secure. ", "");
        HelpText.Text = NasOrganizer.Help;
        PasswordBox.PlaceholderText = string.IsNullOrEmpty(_savedSecret) ? "" : "Saved";
        NameBox.Text = _original.Name;
        HostBox.Text = _original.Host;
        PortBox.Value = _original.Port > 0 ? _original.Port : double.NaN;
        ShareBox.Text = _original.Share;
        FolderBox.Text = _original.Folder;
        UserBox.Text = _original.UserName;
        KeyBox.Text = _original.KeyFile ?? "";
        MusicBox.Text = _original.MusicPattern;
        ShowBox.Text = _original.ShowPattern;
        VideoBox.Text = _original.VideoPattern;
        InsecureBox.IsChecked = _original.InsecureAccepted;
        ProtocolBox.SelectedIndex = (int)_original.Protocol;
        TrustButton.Visibility = Visibility.Collapsed;
        _ready = true;
        ShowProtocol();
    }

    private NasProtocol Protocol => (NasProtocol)Math.Max(0, ProtocolBox.SelectedIndex);

    private NasConnection Read()
    {
        var typed = (_original with
        {
            Name = NameBox.Text,
            Protocol = Protocol,
            Host = HostBox.Text,
            Port = double.IsNaN(PortBox.Value) || Protocol == NasProtocol.Smb ? 0 : (int)PortBox.Value,
            Share = ShareBox.Text,
            Folder = FolderBox.Text,
            UserName = UserBox.Text,
            KeyFile = KeyBox.Text,
            MusicPattern = MusicBox.Text,
            ShowPattern = ShowBox.Text,
            VideoPattern = VideoBox.Text,
            InsecureAccepted = InsecureBox.IsChecked == true,
            HostKey = _hostKey,
        }).Normalize();
        return typed.Name.Length == 0 && typed.Host.Length > 0 ? typed with { Name = typed.Host } : typed;
    }

    private string Secret => PasswordBox.Password.Length > 0 ? PasswordBox.Password : _savedSecret ?? "";

    private void ShowProtocol()
    {
        var protocol = Protocol;
        static Visibility When(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
        InsecurePanel.Visibility = When(protocol == NasProtocol.Ftp);
        PortBox.Visibility = When(protocol != NasProtocol.Smb);
        Grid.SetColumnSpan(HostBox, protocol == NasProtocol.Smb ? 2 : 1);
        PortBox.PlaceholderText = NasConnection.DefaultPort(protocol).ToString();
        ShareBox.Visibility = When(protocol == NasProtocol.Smb);
        Grid.SetColumn(FolderBox, protocol == NasProtocol.Smb ? 1 : 0);
        Grid.SetColumnSpan(FolderBox, protocol == NasProtocol.Smb ? 1 : 2);
        FolderBox.PlaceholderText = protocol == NasProtocol.Smb ? "Such as Converted" : "Such as /volume1/media";
        UserBox.PlaceholderText = protocol == NasProtocol.Smb ? "Empty: your Windows sign-in" : "";
        KeyPanel.Visibility = When(protocol == NasProtocol.Sftp);
        PasswordBox.Header = protocol == NasProtocol.Sftp && KeyBox.Text.Trim().Length > 0 ? "Key passphrase (if it has one)" : "Password";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var allowed = _cts is null && (Protocol != NasProtocol.Ftp || InsecureBox.IsChecked == true);
        IsPrimaryButtonEnabled = allowed;
        IsSecondaryButtonEnabled = allowed;
    }

    private void Changed()
    {
        if (!_ready) return;
        if (!Read().SameServer(_original)) _hostKey = null;
        else _hostKey ??= _original.HostKey;
        _saveAnyway = false;
        PrimaryButtonText = "Save";
        HideResult();
        ShowProtocol();
    }

    private void Text_Changed(object sender, TextChangedEventArgs e) => Changed();

    private void Password_Changed(object sender, RoutedEventArgs e) => Changed();

    private void Protocol_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        PortBox.Value = Protocol == _original.Protocol && _original.Port > 0 ? _original.Port : double.NaN;
        Changed();
    }

    private void Port_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) => Changed();

    private void Check_Changed(object sender, RoutedEventArgs e) => Changed();

    private void HideResult()
    {
        ResultBar.IsOpen = false;
        ResultBar.Visibility = Visibility.Collapsed;
        TrustButton.Visibility = Visibility.Collapsed;
    }

    private void ShowResult(InfoBarSeverity severity, string title, string message, string? trust = null)
    {
        ResultBar.Severity = severity;
        ResultBar.Title = title;
        ResultBar.Message = message;
        TrustButton.Content = trust;
        TrustButton.Visibility = trust is null ? Visibility.Collapsed : Visibility.Visible;
        ResultBar.Visibility = Visibility.Visible;
        ResultBar.IsOpen = true;
        ResultBar.UpdateLayout();
        Scroller.ChangeView(null, double.MaxValue, null);
    }

    private async void Test_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        await TestAsync(save: false);
    }

    private async void Save_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_saveAnyway) Finish(Read());
        else await TestAsync(save: true);
    }

    private async void Trust_Click(object sender, RoutedEventArgs e)
    {
        _hostKey = _offeredKey;
        HideResult();
        await TestAsync(_saveAfterTrust);
    }

    private async Task TestAsync(bool save)
    {
        if (_cts is not null) return;
        var nas = Read();
        var error = nas.Validate() ?? (_viewModel.NasNameTaken(nas.Name, nas.Id) ? "You already have a NAS with that name." : null);
        if (error is not null)
        {
            ShowResult(InfoBarSeverity.Error, "Check the details", error);
            return;
        }
        HideResult();
        _cts = new CancellationTokenSource();
        Busy.Visibility = Visibility.Visible;
        UpdateButtons();
        NasTestResult? result = null;
        Exception? failure = null;
        try
        {
            result = await MainViewModel.TestNasAsync(nas, Secret, _cts.Token);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            Busy.Visibility = Visibility.Collapsed;
            UpdateButtons();
        }
        if (_finished || failure is OperationCanceledException) return;

        if (result is not null)
        {
            if (save)
            {
                Finish(nas);
                return;
            }
            var details = result.CreatedFolder ? $"Created the folder {NasUploader.Display(nas, nas.Folder)}." : "WinConvert can save files there.";
            ShowResult(InfoBarSeverity.Success, "It works", result.Note is null ? details : $"{details} {result.Note}");
            return;
        }
        if (failure is NasHostKeyException key)
        {
            _offeredKey = key.Fingerprint;
            _saveAfterTrust = save;
            if (key.Changed)
                ShowResult(InfoBarSeverity.Error, "This may not be your NAS", $"{key.Message}\n\nIts new key: {key.Fingerprint}", "Trust the new key");
            else
                ShowResult(InfoBarSeverity.Warning, "Is this your NAS?",
                    $"{nas.Host} identifies itself with this key:\n{key.Fingerprint}\n\nWinConvert will remember it and warn you if it ever changes.", "Yes, it's my NAS");
            return;
        }
        if (save)
        {
            _saveAnyway = true;
            PrimaryButtonText = "Save anyway";
        }
        ShowResult(InfoBarSeverity.Error, "That didn't work", failure!.Message);
    }

    private void Finish(NasConnection nas)
    {
        try
        {
            _viewModel.SaveNas(nas, Secret);
            _finished = true;
            Hide();
        }
        catch (Exception ex) when (ex is NasException or IOException or UnauthorizedAccessException)
        {
            ShowResult(InfoBarSeverity.Error, "Couldn't save", ex.Message);
        }
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (args.Cancel) return;
        _finished = true;
        _cts?.Cancel();
    }

    private async void BrowseKey_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker(_window.Id) { CommitButtonText = "Choose" };
            picker.FileTypeFilter.Add("*");
            if (await picker.PickSingleFileAsync() is { } file) KeyBox.Text = file.Path;
        }
        catch (Exception ex)
        {
            ShowResult(InfoBarSeverity.Error, "Couldn't open the file picker", ex.Message);
        }
    }
}
