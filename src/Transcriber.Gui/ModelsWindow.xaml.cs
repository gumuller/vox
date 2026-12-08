using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Transcriber.Models;

namespace Transcriber.Gui;

public partial class ModelsWindow : Window
{
    private readonly ModelManager _manager;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;

    public string? SelectedModelSpec { get; private set; }

    public ModelsWindow(ModelManager manager)
    {
        InitializeComponent();
        WindowBackdropHelper.ApplyDarkTitleBar(this);
        _manager = manager;
        CachePathText.Text = $"Cache: {_manager.ModelsDirectory}";
        RefreshList();
    }

    private void RefreshList()
    {
        ModelsList.ItemsSource = ModelCatalog.Models
            .Select(m => new ModelRowViewModel(m, _manager.IsInstalled(m)))
            .ToList();
    }

    private async void DownloadModel_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading || sender is not Button { Tag: ModelRowViewModel row })
            return;

        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();
        DownloadStatusPanel.Visibility = Visibility.Visible;
        DownloadStatusText.Text = $"Downloading {row.Info.FileName}...";
        DownloadPercentText.Text = "0%";
        DownloadBarFill.Width = 0;

        try
        {
            await _manager.DownloadModelAsync(
                row.Info,
                (downloaded, total) =>
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        var pct = total is > 0 ? Math.Clamp((double)downloaded / total.Value, 0, 1) : 0;
                        DownloadPercentText.Text = $"{pct * 100:0}% ({WhisperModelInfo.FormatBytes(downloaded)})";
                        var maxW = Math.Max(100, DownloadStatusPanel.ActualWidth);
                        DownloadBarFill.Width = maxW * pct;
                    });
                },
                _downloadCts.Token);

            SelectedModelSpec = row.Info.Name;
            RefreshList();
            DownloadStatusText.Text = $"✓ Downloaded {row.Info.Name}";
            DownloadPercentText.Text = "100%";
        }
        catch (OperationCanceledException)
        {
            DownloadStatusText.Text = "Download cancelled.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Download failed: {ex.Message}", "VOX Studio", MessageBoxButton.OK, MessageBoxImage.Error);
            DownloadStatusPanel.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _isDownloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    private void UseModel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ModelRowViewModel row })
        {
            SelectedModelSpec = row.Info.Name;
            DialogResult = true;
            Close();
        }
    }

    private void RemoveModel_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading || sender is not Button { Tag: ModelRowViewModel row })
            return;

        if (_manager.RemoveModel(row.Info.Name, out _))
            RefreshList();
    }

    private void OpenCacheFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_manager.ModelsDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", _manager.ModelsDirectory) { UseShellExecute = true });
    }

    private void LoadCustomModel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Local Whisper GGML Model (.bin)",
            Filter = "Whisper GGML Model (*.bin)|*.bin|All Files (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) == true)
        {
            SelectedModelSpec = dlg.FileName;
            DialogResult = true;
            Close();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _downloadCts?.Cancel();
        base.OnClosed(e);
    }

    private sealed class ModelRowViewModel(WhisperModelInfo info, bool installed)
    {
        public WhisperModelInfo Info { get; } = info;
        public string Name => Info.Name;
        public string HumanSize => Info.HumanSize;
        public string SpeedTier => Info.SpeedTier;
        public string QualityTier => Info.QualityTier;
        public string Description => Info.Description;
        public string ScopeLabel => Info.EnglishOnly ? "English" : "Multilingual";
        public Visibility DefaultBadgeVisibility =>
            Info.Name.Equals(ModelCatalog.DefaultModelName, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        public Visibility InstalledVisibility => installed ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DownloadVisibility => installed ? Visibility.Collapsed : Visibility.Visible;
    }
}
