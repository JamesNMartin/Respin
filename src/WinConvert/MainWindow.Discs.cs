using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using WinConvert.Core.Discs;

namespace WinConvert;

public sealed partial class MainWindow
{
    private bool _discDialogOpen;

    private sealed record TitleRow(DiscTitle Title, CheckBox Check, TextBox? Name);

    private async void AddDisc_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShowDiscDialogAsync(null);
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Couldn't open the disc: {ex.Message}";
        }
    }

    private async Task ShowDiscDialogAsync(string? path)
    {
        if (ViewModel.IsBusy) return;
        if (_discDialogOpen || VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).Any(p => p.Child is ContentDialog))
        {
            ViewModel.StatusMessage = "Close the open dialog first, then add the disc.";
            return;
        }
        _discDialogOpen = true;
        try
        {
            await new DiscDialog(this).ShowAsync(path);
        }
        finally
        {
            _discDialogOpen = false;
        }
    }

    private async Task<string?> PickDiscImageAsync()
    {
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { SuggestedStartLocation = PickerLocationId.VideosLibrary, CommitButtonText = "Open" };
            picker.FileTypeFilter.Add(".iso");
            picker.FileTypeFilter.Add(".img");
            return (await picker.PickSingleFileAsync())?.Path;
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Couldn't open the file picker: {ex.Message}";
            return null;
        }
    }

    private sealed class DiscDialog
    {
        private readonly MainWindow _window;
        private readonly ContentDialog _dialog;
        private readonly ComboBox _drives = new() { MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Choose a drive" };
        private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap };
        private readonly ProgressBar _busy = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        private readonly TextBox _name = new();
        private readonly TextBox _artist = new() { Header = "Artist" };
        private readonly Grid _names = new() { ColumnSpacing = 12, Visibility = Visibility.Collapsed };
        private readonly CheckBox _all = new() { Content = "Select all" };
        private readonly StackPanel _list = new() { Spacing = 4 };
        private readonly StackPanel _titles = new() { Spacing = 4, Visibility = Visibility.Collapsed };
        private readonly List<TitleRow> _rows = [];
        private CancellationTokenSource? _cts;
        private DiscInfo? _disc;
        private bool _updating;

        public DiscDialog(MainWindow window)
        {
            _window = window;
            AutomationProperties.SetName(_drives, "Disc drive");

            var refresh = new Button { Content = new FontIcon { Glyph = "\uE72C", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Stretch };
            ToolTipService.SetToolTip(refresh, "Read the drives again");
            AutomationProperties.SetName(refresh, "Read the drives again");
            refresh.Click += async (_, _) => await ListDrivesAsync(select: true);

            var image = new MenuFlyoutItem { Text = "Disc image (ISO)…" };
            image.Click += async (_, _) => await OpenAsync(await _window.PickDiscImageAsync());
            var folder = new MenuFlyoutItem { Text = "Folder with a copied disc…" };
            folder.Click += async (_, _) => await OpenAsync(await _window.PickFolderAsync());
            var other = new DropDownButton { Content = "Open other", Flyout = new MenuFlyout { Items = { image, folder } } };

            var top = new Grid { ColumnSpacing = 8 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(refresh, 1);
            Grid.SetColumn(other, 2);
            top.Children.Add(_drives);
            top.Children.Add(refresh);
            top.Children.Add(other);

            _names.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _names.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _artist.Width = 230;
            Grid.SetColumn(_artist, 1);
            _names.Children.Add(_name);
            _names.Children.Add(_artist);

            _titles.Children.Add(_all);
            _titles.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 300, Padding = new Thickness(0, 0, 14, 0) });

            _dialog = new ContentDialog
            {
                XamlRoot = window.Content.XamlRoot,
                Title = "Add from a disc",
                Content = new StackPanel { Spacing = 12, MinWidth = 560, Children = { top, _busy, _message, _names, _titles } },
                PrimaryButtonText = "Add",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                IsPrimaryButtonEnabled = false,
                RequestedTheme = (window.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
            };
            _dialog.Resources["ContentDialogMaxWidth"] = 760.0;

            _drives.SelectionChanged += async (_, _) =>
            {
                if (!_updating && _drives.SelectedItem is DiscDrive drive) await ScanAsync(drive.Path);
            };
            _all.Click += (_, _) =>
            {
                var check = _rows.Any(r => r.Check.IsChecked != true);
                foreach (var row in _rows) row.Check.IsChecked = check;
                UpdateSelection();
            };
        }

        public async Task ShowAsync(string? path)
        {
            _dialog.Opened += async (_, _) =>
            {
                await ListDrivesAsync(select: path is null);
                if (path is not null) await OpenAsync(path);
            };
            var result = await _dialog.ShowAsync();
            _cts?.Cancel();
            if (result != ContentDialogResult.Primary || _disc is null) return;

            var names = _rows.Where(r => r.Name is not null).ToDictionary(r => r.Title.Number, r => r.Name!.Text);
            var disc = _disc.Rename(string.IsNullOrWhiteSpace(_name.Text) ? _disc.Name : _name.Text, _artist.Text, names);
            var chosen = _rows.Where(r => r.Check.IsChecked == true).Select(r => r.Title.Number).ToHashSet();
            _window.ViewModel.AddDisc(disc, disc.Titles.Where(t => chosen.Contains(t.Number)).ToList());
        }

        private async Task ListDrivesAsync(bool select)
        {
            _cts?.Cancel();
            Reset();
            _busy.Visibility = Visibility.Visible;
            _message.Text = "Looking for discs…";
            var drives = await Task.Run(DiscScanner.Drives);
            _busy.Visibility = Visibility.Collapsed;
            _message.Text = "";
            _updating = true;
            _drives.ItemsSource = drives;
            _drives.IsEnabled = drives.Count > 0;
            _drives.PlaceholderText = drives.Count > 0 ? "Choose a drive" : "No disc drive found";
            _updating = false;
            if (!select) return;
            if (drives.Count > 0)
            {
                _drives.SelectedIndex = 0;
                return;
            }
            _message.Text = "This PC has no CD, DVD or Blu-ray drive. You can still open a disc image (ISO) or a folder copied from a disc.";
        }

        private async Task OpenAsync(string? path)
        {
            if (path is null) return;
            _updating = true;
            var drive = (_drives.ItemsSource as IReadOnlyList<DiscDrive>)?.FirstOrDefault(d => d.Path[0] == char.ToUpperInvariant(path[0]) && path.Length <= 3);
            _drives.SelectedItem = drive;
            if (drive is null) _drives.PlaceholderText = Path.GetFileName(path);
            _updating = false;
            await ScanAsync(path);
        }

        private void Reset()
        {
            _disc = null;
            _rows.Clear();
            _list.Children.Clear();
            _names.Visibility = _titles.Visibility = Visibility.Collapsed;
            _dialog.IsPrimaryButtonEnabled = false;
            _dialog.PrimaryButtonText = "Add";
            _message.Text = "";
        }

        private async Task ScanAsync(string path)
        {
            _cts?.Cancel();
            var mine = _cts = new CancellationTokenSource();
            Reset();
            _busy.Visibility = Visibility.Visible;
            _message.Text = "Reading the disc…";
            try
            {
                var disc = await _window.ViewModel.ScanDiscAsync(path, mine.Token);
                if (!mine.IsCancellationRequested) Show(disc);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!mine.IsCancellationRequested) _message.Text = ex.Message;
            }
            finally
            {
                if (mine == _cts) _busy.Visibility = Visibility.Collapsed;
            }
        }

        private void Show(DiscInfo disc)
        {
            _disc = disc;
            var isCd = disc.Kind == DiscKind.AudioCd;
            _message.Text = isCd
                ? "Choose the tracks to copy. The names become the file names and tags."
                : "Choose the titles to copy. The longest one is usually the movie; several of similar length are usually episodes.";
            _name.Header = isCd ? "Album" : "Name";
            _name.Text = disc.Name;
            _artist.Text = disc.Artist ?? "";
            _artist.Visibility = isCd ? Visibility.Visible : Visibility.Collapsed;
            foreach (var title in disc.Titles) AddRow(title, isCd);
            _names.Visibility = _titles.Visibility = Visibility.Visible;
            UpdateSelection();
        }

        private void AddRow(DiscTitle title, bool editable)
        {
            var check = new CheckBox { IsChecked = editable || title.IsMain, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            var details = new TextBlock
            {
                Text = title.Describe(),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = editable ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = editable ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(details, 2);
            row.Children.Add(check);
            row.Children.Add(details);
            TextBox? name = null;
            if (editable)
            {
                check.Content = title.Number.ToString();
                check.Width = 64;
                name = new TextBox { Text = title.Name };
                AutomationProperties.SetName(check, $"Copy track {title.Number}");
                AutomationProperties.SetName(name, $"Name of track {title.Number}");
                Grid.SetColumn(name, 1);
                row.Children.Add(name);
            }
            else
            {
                check.Content = title.Name;
            }
            check.Click += (_, _) => UpdateSelection();
            _rows.Add(new TitleRow(title, check, name));
            _list.Children.Add(row);
        }

        private void UpdateSelection()
        {
            var count = _rows.Count(r => r.Check.IsChecked == true);
            _all.IsChecked = count == 0 ? false : count == _rows.Count ? true : null;
            var noun = _disc?.Kind == DiscKind.AudioCd ? "track" : "title";
            _dialog.PrimaryButtonText = count == 0 ? "Add" : $"Add {count} {noun}{(count == 1 ? "" : "s")}";
            _dialog.IsPrimaryButtonEnabled = count > 0;
        }
    }
}
