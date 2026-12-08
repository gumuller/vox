using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;
using Transcriber.Audio;
using Transcriber.Engine;
using Transcriber.Models;
using Transcriber.Output;

namespace Transcriber.Gui;

public partial class MainWindow : Window
{
    private const int VisualizerBarCount = 36;

    private static readonly (string Code, string Label)[] SupportedLanguages =
    [
        ("auto", "Auto"),
        ("en", "English"),
        ("es", "Spanish"),
        ("fr", "French"),
        ("de", "German"),
        ("pt", "Portuguese"),
        ("it", "Italian"),
        ("nl", "Dutch"),
        ("ja", "Japanese"),
        ("ko", "Korean"),
        ("zh", "Chinese"),
        ("ru", "Russian")
    ];

    private readonly ModelManager _modelManager = new();
    private readonly ObservableCollection<SegmentCardVm> _segmentCards = [];
    private readonly List<TranscriptSegment> _segments = [];
    private readonly DispatcherTimer _visualizerTimer;
    private readonly Rectangle[] _bars = new Rectangle[VisualizerBarCount];
    private readonly Rectangle[] _peaks = new Rectangle[VisualizerBarCount];
    private readonly double[] _barHeights = new double[VisualizerBarCount];
    private readonly double[] _peakHeights = new double[VisualizerBarCount];

    private readonly string? _startupFile;
    private readonly bool _smokeTest;
    private readonly string? _smokeOutPath;

    // Warm cached Whisper engine (rebuilt only when model/language/translate/prompt changes)
    private readonly SemaphoreSlim _engineLock = new(1, 1);
    private WhisperEngine? _cachedEngine;
    private string? _cachedEngineKey;

    // Active file transcription state
    private CancellationTokenSource? _fileCts;
    private bool _isTranscribingFile;

    // Active live capture state
    private readonly object _liveLock = new();
    private LiveAudioCapture? _liveCapture;
    private VoiceActivityChunker? _liveChunker;
    private Channel<SpeechChunk>? _liveChannel;
    private Task? _liveWorkerTask;
    private Stopwatch? _liveWatch;
    private bool _isLiveRunning;
    private bool _isLiveTranscribing;
    private double _liveInferenceSeconds;
    private double _liveSpeechSeconds;

    // Last session metadata
    private string _currentSource = "Session";
    private TimeSpan _currentAudioDuration = TimeSpan.Zero;
    private TimeSpan _currentProcessingDuration = TimeSpan.Zero;
    private string _currentModelName = ModelCatalog.DefaultModelName;
    private string _currentBackend = $"CPU ({RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant()})";
    private string _currentLanguage = "auto";
    private double _idlePhase;

    public MainWindow(string? startupFile = null, bool smokeTest = false, string? smokeOutPath = null)
    {
        InitializeComponent();
        WindowBackdropHelper.ApplyDarkTitleBar(this);

        _startupFile = startupFile;
        _smokeTest = smokeTest;
        _smokeOutPath = smokeOutPath;

        ArchPillText.Text = RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant();
        BackendSubtitleText.Text = $"whisper.cpp • {_currentBackend} • 100% local & private";
        TimelineList.ItemsSource = _segmentCards;

        PopulateModels(ModelCatalog.DefaultModelName);
        PopulateLanguages();
        RefreshDevices();
        InitializeVisualizerBars();

        VadSlider.ValueChanged += (_, e) =>
            VadValueText.Text = e.NewValue.ToString("0.000", CultureInfo.InvariantCulture);

        _visualizerTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33) // ~30 fps smooth studio equalizer
        };
        _visualizerTimer.Tick += VisualizerTimer_Tick;
        _visualizerTimer.Start();

        ContentRendered += MainWindow_ContentRendered;
    }

    private async void MainWindow_ContentRendered(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_startupFile))
            return;

        if (_smokeTest)
        {
            var exitCode = 0;
            try
            {
                await TranscribeFilesAsync([_startupFile]);
                if (_segments.Count == 0)
                    throw new InvalidOperationException("Smoke test produced zero transcript segments.");

                if (!string.IsNullOrWhiteSpace(_smokeOutPath))
                {
                    var json = TranscriptFormatter.Format(BuildCurrentResult(), OutputFormat.Json);
                    await File.WriteAllTextAsync(_smokeOutPath, json, new UTF8Encoding(false));
                }
            }
            catch (Exception ex)
            {
                exitCode = 1;
                if (!string.IsNullOrWhiteSpace(_smokeOutPath))
                    await File.WriteAllTextAsync(_smokeOutPath, $"ERROR: {ex}", new UTF8Encoding(false));
            }
            finally
            {
                Environment.ExitCode = exitCode;
                Close();
            }
        }
        else
        {
            await TranscribeFilesAsync([_startupFile]);
        }
    }

    // ─── Model & Device Initialization ─────────────────────────────────────────

    private void PopulateModels(string selectSpec)
    {
        var items = ModelCatalog.Models
            .Select(m => new ModelComboItem(m.Name, m.Name, m.HumanSize, _modelManager.IsInstalled(m)))
            .ToList();

        if (File.Exists(selectSpec) && items.All(i => !i.Spec.Equals(selectSpec, StringComparison.OrdinalIgnoreCase)))
        {
            var fi = new FileInfo(selectSpec);
            items.Insert(0, new ModelComboItem(selectSpec, Path.GetFileNameWithoutExtension(selectSpec), WhisperModelInfo.FormatBytes(fi.Length), true));
        }

        ModelCombo.ItemsSource = items;
        var chosen = items.FirstOrDefault(i => i.Spec.Equals(selectSpec, StringComparison.OrdinalIgnoreCase)) ?? items[0];
        ModelCombo.SelectedItem = chosen;
    }

    private void PopulateLanguages()
    {
        LanguageCombo.ItemsSource = SupportedLanguages
            .Select(l => new LangComboItem(l.Code, l.Label))
            .ToList();
        LanguageCombo.SelectedIndex = 0;
    }

    private void RefreshDevices()
    {
        var loopback = SourceLoopbackRadio.IsChecked == true;
        var devices = loopback
            ? AudioDeviceService.ListLoopbackDevices()
            : AudioDeviceService.ListCaptureDevices();

        var items = devices
            .Select(d => new DeviceComboItem(d.Index, d.IsDefault ? $"★ {d.Name}" : d.Name))
            .ToList();

        if (items.Count == 0)
            items.Add(new DeviceComboItem(-1, loopback ? "(No playback devices)" : "(No microphones detected)"));

        DeviceCombo.ItemsSource = items;
        var defIdx = devices.ToList().FindIndex(d => d.IsDefault);
        DeviceCombo.SelectedIndex = defIdx >= 0 ? defIdx : 0;
    }

    private string SelectedModelSpec =>
        (ModelCombo.SelectedItem as ModelComboItem)?.Spec ?? ModelCatalog.DefaultModelName;

    private string SelectedLanguageCode =>
        (LanguageCombo.SelectedItem as LangComboItem)?.Code ?? "auto";

    // ─── Warm Whisper Engine Resolution & Download ─────────────────────────────

    private async Task<WhisperEngine> GetOrLoadEngineAsync(CancellationToken cancellationToken)
    {
        var modelSpec = SelectedModelSpec;
        var lang = SelectedLanguageCode;
        var translate = TranslateToggle.IsChecked == true;
        var prompt = PromptTextBox.Text?.Trim();
        var cacheKey = $"{modelSpec}|{lang}|{translate}|{prompt}";

        await _engineLock.WaitAsync(cancellationToken);
        try
        {
            if (_cachedEngine is not null && _cachedEngineKey == cacheKey)
                return _cachedEngine;

            SetToast($"Checking model {Path.GetFileName(modelSpec)}...", ColorFromHex("#00E5FF"));

            var resolved = await _modelManager.EnsureModelAsync(
                modelSpec,
                onProgress: (downloaded, total) =>
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        ModelDownloadBarTrack.Visibility = Visibility.Visible;
                        var pct = total is > 0 ? Math.Clamp((double)downloaded / total.Value, 0, 1) : 0;
                        ModelDownloadBarFill.Width = ModelDownloadBarTrack.Width * pct;
                        SetToast($"Downloading {modelSpec}... {pct * 100:0}% ({WhisperModelInfo.FormatBytes(downloaded)})", ColorFromHex("#00E5FF"));
                    });
                },
                cancellationToken);

            Dispatcher.Invoke(() =>
            {
                ModelDownloadBarTrack.Visibility = Visibility.Collapsed;
                if (resolved.WasDownloaded)
                    PopulateModels(modelSpec);
                SetToast($"Loading {resolved.DisplayName}...", ColorFromHex("#A78BFA"));
            });

            _cachedEngine?.Dispose();
            _cachedEngine = null;

            var engine = await Task.Run(() => WhisperEngine.Create(new WhisperOptions(
                ModelPath: resolved.FilePath,
                ModelDisplayName: resolved.DisplayName,
                EnglishOnly: resolved.EnglishOnly,
                Language: lang,
                Translate: translate,
                Prompt: prompt,
                UseGpu: false)), cancellationToken);

            _cachedEngine = engine;
            _cachedEngineKey = cacheKey;
            _currentModelName = resolved.DisplayName;
            _currentBackend = engine.BackendName;
            _currentLanguage = engine.EffectiveLanguage;

            Dispatcher.Invoke(() =>
            {
                BackendSubtitleText.Text = $"whisper.cpp • {engine.BackendName} • {engine.Threads} threads • 100% local";
                LangStatText.Text = $"lang: {engine.EffectiveLanguage}";
            });

            return engine;
        }
        finally
        {
            _engineLock.Release();
        }
    }

    // ─── File Transcription ────────────────────────────────────────────────────

    private async Task TranscribeFilesAsync(IReadOnlyList<string> filePaths)
    {
        if (_isTranscribingFile || _isLiveRunning || filePaths.Count == 0)
            return;

        _isTranscribingFile = true;
        _fileCts = new CancellationTokenSource();
        BrowseFilesButton.IsEnabled = false;
        RecordButton.IsEnabled = false;
        CancelFileButton.Visibility = Visibility.Visible;

        ClearTranscriptData();
        var totalAudio = TimeSpan.Zero;
        var totalProc = TimeSpan.Zero;

        try
        {
            var engine = await GetOrLoadEngineAsync(_fileCts.Token);

            for (var i = 0; i < filePaths.Count; i++)
            {
                _fileCts.Token.ThrowIfCancellationRequested();
                var path = filePaths[i];
                var fileName = Path.GetFileName(path);
                _currentSource = filePaths.Count == 1 ? fileName : $"{filePaths.Count} files";

                FileStatusText.Text = $"Decoding {fileName} ({i + 1}/{filePaths.Count})...";
                FileSpeedText.Text = string.Empty;
                SetFileProgress(0);

                var decoded = await Task.Run(() => AudioDecoder.DecodeFile(path), _fileCts.Token);
                if (decoded.Samples.Length == 0)
                    continue;

                FileStatusText.Text = $"Transcribing {fileName} ({TranscriptFormatter.FormatShortTimestamp(decoded.Duration)})...";
                var sw = Stopwatch.StartNew();

                var result = await engine.TranscribeAsync(
                    fileName,
                    decoded.Samples,
                    onProgress: pct =>
                    {
                        Dispatcher.InvokeAsync(() =>
                        {
                            SetFileProgress(pct / 100.0);
                            if (pct > 0 && sw.Elapsed.TotalSeconds > 0.2)
                            {
                                var estRtf = (decoded.Duration.TotalSeconds * (pct / 100.0)) / sw.Elapsed.TotalSeconds;
                                FileSpeedText.Text = $"⚡ {estRtf:0.1}x";
                            }
                        });
                    },
                    onSegment: seg =>
                    {
                        Dispatcher.InvokeAsync(() => AddSegment(seg));
                    },
                    cancellationToken: _fileCts.Token);

                sw.Stop();
                totalAudio += result.AudioDuration;
                totalProc += result.ProcessingDuration;
                _currentLanguage = result.DetectedLanguage;
                _currentAudioDuration = totalAudio;
                _currentProcessingDuration = totalProc;

                SetFileProgress(1.0);
                FileStatusText.Text = $"✓ Finished {fileName}";
                FileSpeedText.Text = $"⚡ {result.RealtimeFactor:0.1}x realtime";
                UpdateStatsFooter();
                RefreshFormattedTextIfVisible();
            }

            SetToast($"✓ Transcribed {_segments.Count} segment(s) ({BuildCurrentResult().WordCount:N0} words)", ColorFromHex("#34D399"));
        }
        catch (OperationCanceledException)
        {
            FileStatusText.Text = "Transcription cancelled";
            SetToast("Transcription cancelled.", ColorFromHex("#FBBF24"));
        }
        catch (Exception ex)
        {
            FileStatusText.Text = "Error during transcription";
            SetToast($"Error: {ex.Message}", ColorFromHex("#FB7185"));
            if (!_smokeTest)
                MessageBox.Show(this, ex.Message, "VOX Studio — Transcription Error", MessageBoxButton.OK, MessageBoxImage.Error);
            else
                throw;
        }
        finally
        {
            _isTranscribingFile = false;
            _fileCts?.Dispose();
            _fileCts = null;
            BrowseFilesButton.IsEnabled = true;
            RecordButton.IsEnabled = true;
            CancelFileButton.Visibility = Visibility.Collapsed;
        }
    }

    private void SetFileProgress(double fraction)
    {
        var maxWidth = Math.Max(40, FileProgressTrack.ActualWidth);
        FileProgressFill.Width = maxWidth * Math.Clamp(fraction, 0, 1);
    }

    // ─── Live Microphone & System Loopback Studio ──────────────────────────────

    private async void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLiveRunning)
            await StopLiveAsync();
        else
            await StartLiveAsync();
    }

    private async Task StartLiveAsync()
    {
        if (_isLiveRunning || _isTranscribingFile)
            return;

        if (DeviceCombo.SelectedItem is not DeviceComboItem devItem || devItem.Index < 0)
        {
            SetToast("No active audio device available.", ColorFromHex("#FB7185"));
            return;
        }

        RecordButton.IsEnabled = false;
        BrowseFilesButton.IsEnabled = false;
        SourceMicRadio.IsEnabled = false;
        SourceLoopbackRadio.IsEnabled = false;
        DeviceCombo.IsEnabled = false;

        try
        {
            var engine = await GetOrLoadEngineAsync(CancellationToken.None);
            var loopback = SourceLoopbackRadio.IsChecked == true;
            var capture = new LiveAudioCapture(devItem.Index, loopback);
            var chunker = new VoiceActivityChunker(
                sampleRate: AudioDecoder.TargetSampleRate,
                vadThreshold: (float)VadSlider.Value,
                silenceMs: 700,
                maxChunkSeconds: 12);

            var channel = Channel.CreateUnbounded<SpeechChunk>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

            lock (_liveLock)
            {
                _liveCapture = capture;
                _liveChunker = chunker;
                _liveChannel = channel;
                _liveInferenceSeconds = 0;
                _liveSpeechSeconds = 0;
                _isLiveTranscribing = false;
                _liveWatch = Stopwatch.StartNew();
                _isLiveRunning = true;
            }

            _currentSource = loopback ? $"System Audio ({capture.DeviceName})" : $"Microphone ({capture.DeviceName})";

            capture.SamplesAvailable += samples =>
            {
                IReadOnlyList<SpeechChunk> chunks;
                lock (_liveLock)
                    chunks = chunker.PushSamples(samples);

                foreach (var c in chunks)
                    channel.Writer.TryWrite(c);
            };

            capture.CaptureStopped += ex =>
            {
                if (ex is not null)
                    Dispatcher.InvokeAsync(() => SetToast($"Audio device stopped: {ex.Message}", ColorFromHex("#FB7185")));
            };

            _liveWorkerTask = Task.Run(async () =>
            {
                var rollingContext = new StringBuilder();
                await foreach (var chunk in channel.Reader.ReadAllAsync(CancellationToken.None))
                {
                    lock (_liveLock) _isLiveTranscribing = true;
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        var ctx = rollingContext.Length > 0 ? rollingContext.ToString() : null;
                        var segs = await engine.TranscribeChunkAsync(chunk.Samples, chunk.StartOffset, ctx, CancellationToken.None);
                        sw.Stop();

                        lock (_liveLock)
                        {
                            _liveInferenceSeconds += sw.Elapsed.TotalSeconds;
                            _liveSpeechSeconds += chunk.Duration.TotalSeconds;
                        }

                        if (segs.Count > 0)
                        {
                            foreach (var s in segs)
                            {
                                if (rollingContext.Length > 0)
                                    rollingContext.Append(' ');
                                rollingContext.Append(s.Text);
                                if (rollingContext.Length > 360)
                                    rollingContext.Remove(0, rollingContext.Length - 280);
                            }

                            await Dispatcher.InvokeAsync(() =>
                            {
                                foreach (var s in segs)
                                    AddSegment(s);
                                _currentLanguage = segs[^1].Language;
                                _currentAudioDuration = _liveWatch?.Elapsed ?? TimeSpan.Zero;
                                _currentProcessingDuration = TimeSpan.FromSeconds(_liveInferenceSeconds);
                                UpdateStatsFooter();
                                RefreshFormattedTextIfVisible();
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        await Dispatcher.InvokeAsync(() => SetToast($"Decode error: {ex.Message}", ColorFromHex("#FB7185")));
                    }
                    finally
                    {
                        lock (_liveLock) _isLiveTranscribing = false;
                    }
                }
            });

            capture.Start();

            RecordButton.Content = "■  Stop Live";
            RecordButton.Background = (Brush)FindResource("StopButtonGradient");
            RecordButton.Foreground = Brushes.White;
            RecordButton.IsEnabled = true;
            PauseButton.IsEnabled = true;
            PauseButton.Content = "❚❚ Pause";
            LiveCardBorder.BorderBrush = (Brush)FindResource("AccentMint");
            SetToast($"Live capture started ({(loopback ? "System Audio" : "Mic")}).", ColorFromHex("#34D399"));
        }
        catch (Exception ex)
        {
            SetToast($"Could not start audio capture: {ex.Message}", ColorFromHex("#FB7185"));
            ResetLiveControls();
        }
    }

    private async Task StopLiveAsync()
    {
        if (!_isLiveRunning)
            return;

        RecordButton.IsEnabled = false;
        PauseButton.IsEnabled = false;
        SetToast("Finalizing remaining audio...", ColorFromHex("#A78BFA"));

        LiveAudioCapture? capture;
        Channel<SpeechChunk>? channel;
        Task? worker;
        SpeechChunk? tail;

        lock (_liveLock)
        {
            _isLiveRunning = false;
            capture = _liveCapture;
            channel = _liveChannel;
            worker = _liveWorkerTask;
            tail = _liveChunker?.Flush();
            _liveWatch?.Stop();
        }

        capture?.Stop();
        if (tail is not null)
            channel?.Writer.TryWrite(tail);
        channel?.Writer.TryComplete();

        if (worker is not null)
        {
            try { await worker; } catch { }
        }

        capture?.Dispose();

        lock (_liveLock)
        {
            _liveCapture = null;
            _liveChunker = null;
            _liveChannel = null;
            _liveWorkerTask = null;
        }

        ResetLiveControls();
        UpdateStatsFooter();
        RefreshFormattedTextIfVisible();
        SetToast($"✓ Live session stopped — {BuildCurrentResult().WordCount:N0} words captured.", ColorFromHex("#34D399"));
    }

    private void ResetLiveControls()
    {
        RecordButton.Content = "●  Start Live";
        RecordButton.Background = (Brush)FindResource("RecordButtonGradient");
        RecordButton.Foreground = new SolidColorBrush(ColorFromHex("#04101B"));
        RecordButton.IsEnabled = true;
        PauseButton.IsEnabled = false;
        PauseButton.Content = "❚❚ Pause";
        BrowseFilesButton.IsEnabled = true;
        SourceMicRadio.IsEnabled = true;
        SourceLoopbackRadio.IsEnabled = true;
        DeviceCombo.IsEnabled = true;
        LiveCardBorder.BorderBrush = (Brush)FindResource("BorderSubtle");
        LiveStateText.Text = "● READY";
        LiveStateText.Foreground = (Brush)FindResource("TextSecondary");
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isLiveRunning || _liveCapture is null)
            return;

        _liveCapture.IsPaused = !_liveCapture.IsPaused;
        PauseButton.Content = _liveCapture.IsPaused ? "▶ Resume" : "❚❚ Pause";
        SetToast(_liveCapture.IsPaused ? "Live capture paused." : "Live capture resumed.", ColorFromHex("#FBBF24"));
    }

    // ─── 60/30fps Neon Equalizer Visualizer ────────────────────────────────────

    private void InitializeVisualizerBars()
    {
        VisualizerCanvas.Children.Clear();
        for (var i = 0; i < VisualizerBarCount; i++)
        {
            var bar = new Rectangle
            {
                RadiusX = 2.5,
                RadiusY = 2.5,
                Fill = new SolidColorBrush(ColorFromHex("#1E2D45"))
            };
            var peak = new Rectangle
            {
                RadiusX = 1.5,
                RadiusY = 1.5,
                Height = 2.5,
                Fill = new SolidColorBrush(ColorFromHex("#00E5FF")),
                Opacity = 0.75
            };
            _bars[i] = bar;
            _peaks[i] = peak;
            VisualizerCanvas.Children.Add(bar);
            VisualizerCanvas.Children.Add(peak);
        }
    }

    private void VisualizerCanvas_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RenderVisualizerFrame();

    private void VisualizerTimer_Tick(object? sender, EventArgs e)
    {
        _idlePhase += 0.11;
        RenderVisualizerFrame();
    }

    private void RenderVisualizerFrame()
    {
        var width = VisualizerCanvas.ActualWidth;
        var height = VisualizerCanvas.ActualHeight;
        if (width < 40 || height < 20)
            return;

        var gap = 3.5;
        var barWidth = Math.Max(3.0, (width - gap * (VisualizerBarCount - 1)) / VisualizerBarCount);
        var maxBarHeight = height - 8;

        float[]? levels = null;
        bool active;
        bool speaking = false;
        bool transcribing = false;
        bool paused = false;
        TimeSpan elapsed = TimeSpan.Zero;

        lock (_liveLock)
        {
            active = _isLiveRunning;
            if (active && _liveChunker is not null && _liveCapture is not null)
            {
                levels = _liveChunker.GetMeterLevels();
                speaking = _liveChunker.IsSpeechActive;
                transcribing = _isLiveTranscribing;
                paused = _liveCapture.IsPaused;
                elapsed = _liveWatch?.Elapsed ?? TimeSpan.Zero;
            }
        }

        if (active)
        {
            LiveTimerText.Text = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
            if (paused)
            {
                LiveStateText.Text = "❚❚ PAUSED";
                LiveStateText.Foreground = (Brush)FindResource("AccentAmber");
            }
            else if (transcribing)
            {
                LiveStateText.Text = "⚡ TRANSCRIBING";
                LiveStateText.Foreground = (Brush)FindResource("AccentViolet");
            }
            else if (speaking)
            {
                LiveStateText.Text = "◉ SPEAKING";
                LiveStateText.Foreground = (Brush)FindResource("AccentMint");
            }
            else
            {
                LiveStateText.Text = "● LISTENING";
                LiveStateText.Foreground = (Brush)FindResource("AccentCyan");
            }
        }

        for (var i = 0; i < VisualizerBarCount; i++)
        {
            double targetNorm;
            if (active && levels is not null && !paused)
            {
                // Map the 24-sample VAD history smoothly across 36 studio bars with gentle center emphasis
                var srcPos = (double)i / (VisualizerBarCount - 1) * (levels.Length - 1);
                var idx0 = (int)srcPos;
                var idx1 = Math.Min(idx0 + 1, levels.Length - 1);
                var frac = srcPos - idx0;
                var raw = levels[idx0] * (1 - frac) + levels[idx1] * frac;
                var shimmer = 0.03 * Math.Sin(_idlePhase * 1.8 + i * 0.45);
                targetNorm = Math.Clamp(raw + shimmer, 0.05, 1.0);
            }
            else
            {
                // Subtle calm neon studio idle breath wave
                var centerWeight = 1.0 - Math.Abs((i - (VisualizerBarCount - 1) / 2.0) / (VisualizerBarCount / 2.0));
                var wave = 0.5 + 0.5 * Math.Sin(_idlePhase + i * 0.34);
                targetNorm = 0.07 + 0.14 * centerWeight * wave;
            }

            var targetPx = Math.Max(4.0, targetNorm * maxBarHeight);
            _barHeights[i] = targetPx > _barHeights[i]
                ? _barHeights[i] * 0.35 + targetPx * 0.65
                : _barHeights[i] * 0.80 + targetPx * 0.20;

            if (_barHeights[i] >= _peakHeights[i])
                _peakHeights[i] = _barHeights[i];
            else
                _peakHeights[i] = Math.Max(_barHeights[i], _peakHeights[i] - 1.3);

            var x = i * (barWidth + gap);
            var h = _barHeights[i];
            var y = height - h;

            var bar = _bars[i];
            bar.Width = barWidth;
            bar.Height = h;
            Canvas.SetLeft(bar, x);
            Canvas.SetTop(bar, y);

            var normH = h / maxBarHeight;
            var barColor = !active || paused
                ? ColorFromHex("#1E3A5F")
                : normH >= 0.78
                    ? ColorFromHex("#FB7185")
                    : normH >= 0.52
                        ? ColorFromHex("#FBBF24")
                        : speaking
                            ? ColorFromHex("#34D399")
                            : ColorFromHex("#00E5FF");

            ((SolidColorBrush)bar.Fill).Color = barColor;

            var peak = _peaks[i];
            peak.Width = barWidth;
            Canvas.SetLeft(peak, x);
            Canvas.SetTop(peak, Math.Max(1, height - _peakHeights[i] - 4));
            ((SolidColorBrush)peak.Fill).Color = active && !paused ? barColor : ColorFromHex("#38BDF8");
            peak.Opacity = active && !paused ? 0.9 : 0.35;
        }
    }

    // ─── Transcript Display & Export ───────────────────────────────────────────

    private void AddSegment(TranscriptSegment segment)
    {
        _segments.Add(segment);
        _segmentCards.Add(new SegmentCardVm(segment));
        UpdateWorkspaceVisibility();
        TimelineScroll.ScrollToEnd();
    }

    private void ClearTranscriptData()
    {
        _segments.Clear();
        _segmentCards.Clear();
        _currentAudioDuration = TimeSpan.Zero;
        _currentProcessingDuration = TimeSpan.Zero;
        FormattedTextBox.Text = string.Empty;
        UpdateWorkspaceVisibility();
        UpdateStatsFooter();
    }

    private void UpdateWorkspaceVisibility()
    {
        var hasData = _segments.Count > 0;
        EmptyStatePanel.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;

        if (!hasData)
        {
            TimelineScroll.Visibility = Visibility.Collapsed;
            FormattedTextBox.Visibility = Visibility.Collapsed;
            return;
        }

        var isTimeline = TabTimeline.IsChecked == true;
        TimelineScroll.Visibility = isTimeline ? Visibility.Visible : Visibility.Collapsed;
        FormattedTextBox.Visibility = isTimeline ? Visibility.Collapsed : Visibility.Visible;

        if (!isTimeline)
            RefreshFormattedTextIfVisible();
    }

    private OutputFormat ActiveOutputFormat()
    {
        if (TabSrt.IsChecked == true) return OutputFormat.Srt;
        if (TabVtt.IsChecked == true) return OutputFormat.Vtt;
        if (TabJson.IsChecked == true) return OutputFormat.Json;
        if (TabMd.IsChecked == true) return OutputFormat.Markdown;
        return OutputFormat.Txt;
    }

    private void RefreshFormattedTextIfVisible()
    {
        if (TabTimeline.IsChecked == true || _segments.Count == 0)
            return;

        FormattedTextBox.Text = TranscriptFormatter.Format(BuildCurrentResult(), ActiveOutputFormat());
    }

    private TranscriptResult BuildCurrentResult() => new(
        Source: _currentSource,
        AudioDuration: _currentAudioDuration,
        ProcessingDuration: _currentProcessingDuration,
        ModelName: _currentModelName,
        Backend: _currentBackend,
        DetectedLanguage: _currentLanguage,
        Segments: _segments);

    private void UpdateStatsFooter()
    {
        var res = BuildCurrentResult();
        WordsStatText.Text = $"{res.WordCount:N0} words";
        SegmentsStatText.Text = $"{res.Segments.Count:N0} segments";
        DurationStatText.Text = TranscriptFormatter.FormatShortTimestamp(res.AudioDuration);
        SpeedStatText.Text = res.RealtimeFactor > 0.05 ? $"⚡ {res.RealtimeFactor:0.1}x realtime" : string.Empty;
        LangStatText.Text = $"lang: {res.DetectedLanguage}";
    }

    private void SetToast(string message, Color color)
    {
        ToastText.Text = message;
        ToastText.Foreground = new SolidColorBrush(color);
    }

    // ─── Event Handlers ────────────────────────────────────────────────────────

    private async void BrowseFiles_Click(object sender, RoutedEventArgs e) =>
        await OpenFilePickerAsync();

    private async void DropZone_Click(object sender, MouseButtonEventArgs e)
    {
        if (!_isTranscribingFile && !_isLiveRunning)
            await OpenFilePickerAsync();
    }

    private async Task OpenFilePickerAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Audio or Video Files to Transcribe",
            Multiselect = true,
            Filter = "Audio & Video Files|*.mp3;*.wav;*.m4a;*.mp4;*.aac;*.flac;*.wma;*.ogg;*.mov;*.mkv;*.avi|All Files (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
            await TranscribeFilesAsync(dlg.FileNames);
    }

    private void CancelFile_Click(object sender, RoutedEventArgs e) =>
        _fileCts?.Cancel();

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            DropZoneBorder.BorderBrush = (Brush)FindResource("AccentCyan");
            DropZoneBorder.Background = new SolidColorBrush(ColorFromHex("#102438"));
            DropZoneHeadline.Text = "Release to transcribe now";
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void Window_DragLeave(object sender, DragEventArgs e) =>
        ResetDropZoneStyle();

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        ResetDropZoneStyle();
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            var valid = paths.Where(File.Exists).ToList();
            if (valid.Count > 0)
                await TranscribeFilesAsync(valid);
        }
    }

    private void ResetDropZoneStyle()
    {
        DropZoneBorder.BorderBrush = new SolidColorBrush(ColorFromHex("#273A57"));
        DropZoneBorder.Background = new SolidColorBrush(ColorFromHex("#0C1322"));
        DropZoneHeadline.Text = "Drop audio or video files here";
    }

    private void LiveSource_Changed(object sender, RoutedEventArgs e)
    {
        if (DeviceCombo is not null)
            RefreshDevices();
    }

    private void RefreshDevices_Click(object sender, RoutedEventArgs e)
    {
        RefreshDevices();
        SetToast("Refreshed Windows audio devices.", ColorFromHex("#00E5FF"));
    }

    private void ModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        _cachedEngineKey = null;
    }

    private void EngineSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        _cachedEngineKey = null;
    }

    private void PromptTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PromptPlaceholder.Visibility = string.IsNullOrEmpty(PromptTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        _cachedEngineKey = null;
    }

    private void OpenModelsManager_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ModelsWindow(_modelManager) { Owner = this };
        var ok = dlg.ShowDialog();
        PopulateModels(ok == true && !string.IsNullOrWhiteSpace(dlg.SelectedModelSpec)
            ? dlg.SelectedModelSpec
            : SelectedModelSpec);
    }

    private void ViewTab_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
            UpdateWorkspaceVisibility();
    }

    private void SegmentCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SegmentCardVm vm })
        {
            if (ClipboardHelper.TrySetText(vm.Text))
                SetToast($"✓ Copied segment [{vm.TimeRange}]", ColorFromHex("#34D399"));
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_segments.Count == 0)
        {
            SetToast("Nothing to copy yet.", ColorFromHex("#FBBF24"));
            return;
        }

        var fmt = TabTimeline.IsChecked == true ? OutputFormat.Txt : ActiveOutputFormat();
        var text = TranscriptFormatter.Format(BuildCurrentResult(), fmt);
        if (ClipboardHelper.TrySetText(text))
            SetToast($"✓ Copied {BuildCurrentResult().WordCount:N0} words ({fmt.ToString().ToUpperInvariant()}) to clipboard!", ColorFromHex("#34D399"));
        else
            SetToast("Could not access Windows clipboard.", ColorFromHex("#FB7185"));
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_segments.Count == 0)
        {
            SetToast("Nothing to export yet.", ColorFromHex("#FBBF24"));
            return;
        }

        var activeFmt = ActiveOutputFormat();
        var defaultFilterIdx = activeFmt switch
        {
            OutputFormat.Srt => 2,
            OutputFormat.Vtt => 3,
            OutputFormat.Json => 4,
            OutputFormat.Markdown => 5,
            _ => 1
        };

        var dlg = new SaveFileDialog
        {
            Title = "Export Transcript",
            FileName = $"transcript-{DateTime.Now:yyyyMMdd-HHmmss}",
            Filter = "Plain Text (*.txt)|*.txt|SubRip Subtitles (*.srt)|*.srt|WebVTT Subtitles (*.vtt)|*.vtt|JSON (*.json)|*.json|Markdown (*.md)|*.md",
            FilterIndex = defaultFilterIdx
        };

        if (dlg.ShowDialog(this) != true)
            return;

        var fmt = TranscriptFormatter.InferFromPath(dlg.FileName, activeFmt);
        var payload = TranscriptFormatter.Format(BuildCurrentResult(), fmt);
        await File.WriteAllTextAsync(dlg.FileName, payload, new UTF8Encoding(false));
        SetToast($"✓ Exported {Path.GetFileName(dlg.FileName)}", ColorFromHex("#34D399"));
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        ClearTranscriptData();
        SetToast("Cleared transcript.", ColorFromHex("#94A3B8"));
    }

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (ctrl && e.Key == Key.O && !_isTranscribingFile && !_isLiveRunning)
        {
            e.Handled = true;
            await OpenFilePickerAsync();
        }
        else if (ctrl && e.Key == Key.R && !_isTranscribingFile)
        {
            e.Handled = true;
            if (_isLiveRunning) await StopLiveAsync();
            else await StartLiveAsync();
        }
        else if (ctrl && e.Key == Key.S)
        {
            e.Handled = true;
            Export_Click(this, new RoutedEventArgs());
        }
        else if (ctrl && shift && e.Key == Key.C)
        {
            e.Handled = true;
            Copy_Click(this, new RoutedEventArgs());
        }
        else if (e.Key == Key.Space && _isLiveRunning && !PromptTextBox.IsKeyboardFocused)
        {
            e.Handled = true;
            PauseButton_Click(this, new RoutedEventArgs());
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _visualizerTimer.Stop();
        _fileCts?.Cancel();
        _liveCapture?.Dispose();
        _cachedEngine?.Dispose();
        base.OnClosed(e);
    }

    private static Color ColorFromHex(string hex) =>
        (Color)ColorConverter.ConvertFromString(hex);

    // ─── View Models ───────────────────────────────────────────────────────────

    private sealed record ModelComboItem(string Spec, string Name, string Size, bool Installed)
    {
        public override string ToString() => Installed ? $"✓ {Name}  ({Size})" : $"⬇ {Name}  ({Size})";
    }

    private sealed record LangComboItem(string Code, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record DeviceComboItem(int Index, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class SegmentCardVm(TranscriptSegment segment)
    {
        public string TimeRange { get; } =
            $"{TranscriptFormatter.FormatShortTimestamp(segment.Start)} → {TranscriptFormatter.FormatShortTimestamp(segment.End)}";
        public string Text { get; } = segment.Text;
    }
}
