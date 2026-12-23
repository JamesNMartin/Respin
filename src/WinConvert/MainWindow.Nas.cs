using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinConvert.Core.Nas;
using WinConvert.ViewModels;

namespace WinConvert;

public sealed partial class MainWindow
{
    private bool _closingAfterSending;

    private bool IsDialogOpen => VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).Any(p => p.Child is ContentDialog);

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!ViewModel.IsSending || _closingAfterSending) return;
        args.Cancel = true;
        _closingAfterSending = true;
        await ViewModel.StopSendingAsync(TimeSpan.FromSeconds(15));
        Close();
    }

    private async Task EditNasAsync(NasConnection? nas)
    {
        if (ViewModel.IsBusy || IsDialogOpen) return;
        try
        {
            await new NasDialog(ViewModel, AppWindow, nas)
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = (Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
            }.ShowAsync();
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Something went wrong: {ex.Message}";
        }
    }

    private async void SendToNas_Click(object sender, RoutedEventArgs e)
    {
        var wanted = SendToNasBox.IsChecked == true;
        if (wanted && !ViewModel.HasNas) await EditNasAsync(null);
        ViewModel.SendToNas = wanted && ViewModel.HasNas;
        SendToNasBox.IsChecked = ViewModel.SendToNas;
    }

    private async void AddNas_Click(object sender, RoutedEventArgs e) => await EditNasAsync(null);

    private async void EditNas_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NasConnection nas) await EditNasAsync(nas);
    }

    private async void EditSelectedNas_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedNas is { } nas) await EditNasAsync(nas);
    }

    private async void RemoveNas_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NasConnection nas || ViewModel.IsBusy || IsDialogOpen) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Remove \"{nas.Name}\"?",
            Content = "WinConvert forgets this connection and its password. Files on the NAS stay there.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = (Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) ViewModel.RemoveNas(nas);
    }

    private async void SendAgain_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ConversionItem item) await SendAgainAsync(() => ViewModel.SendAgainAsync([item]));
    }

    private async void SendAllAgain_Click(object sender, RoutedEventArgs e) => await SendAgainAsync(ViewModel.SendAllAgainAsync);

    private async Task SendAgainAsync(Func<Task> send)
    {
        try
        {
            await send();
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Something went wrong: {ex.Message}";
        }
    }
}
