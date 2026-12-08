using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Transcriber.Audio;

#pragma warning disable CS0618 // WasapiCapture/WasapiLoopbackCapture remain supported for simple cross-device capture
public sealed class LiveAudioCapture : IDisposable
{
    private readonly MMDevice _device;
    private readonly WasapiCapture _capture;
    private readonly object _stateLock = new();
    private bool _paused;
    private bool _disposed;

    public string DeviceName { get; }
    public bool IsLoopback { get; }
    public int NativeSampleRate => _capture.WaveFormat.SampleRate;
    public int NativeChannels => _capture.WaveFormat.Channels;

    public bool IsPaused
    {
        get { lock (_stateLock) return _paused; }
        set { lock (_stateLock) _paused = value; }
    }

    public event Action<float[]>? SamplesAvailable;
    public event Action<Exception?>? CaptureStopped;

    public LiveAudioCapture(int? deviceIndex = null, bool loopback = false)
    {
        IsLoopback = loopback;
        _device = AudioDeviceService.GetCaptureDevice(deviceIndex, loopback);
        DeviceName = _device.FriendlyName;
        _capture = loopback
            ? new WasapiLoopbackCapture(_device)
            : new WasapiCapture(_device);

        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
    }

    public void Start() => _capture.StartRecording();

    public void Stop()
    {
        try
        {
            _capture.StopRecording();
        }
        catch
        {
            // Ignore stop errors if already stopped
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || IsPaused)
            return;

        var samples = AudioDecoder.ConvertBufferTo16kMono(e.Buffer, e.BytesRecorded, _capture.WaveFormat);
        if (samples.Length > 0)
            SamplesAvailable?.Invoke(samples);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e) =>
        CaptureStopped?.Invoke(e.Exception);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _capture.DataAvailable -= OnDataAvailable;
        _capture.RecordingStopped -= OnRecordingStopped;
        try { _capture.StopRecording(); } catch { }
        _capture.Dispose();
        _device.Dispose();
    }
}
