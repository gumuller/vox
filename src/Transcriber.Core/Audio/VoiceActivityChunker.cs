namespace Transcriber.Audio;

public sealed record SpeechChunk(
    float[] Samples,
    TimeSpan StartOffset,
    TimeSpan Duration);

/// <summary>
/// Energy-based Voice Activity Detector and speech chunker for real-time 16 kHz mono audio streams.
/// Keeps a pre-roll buffer so speech onset is never clipped, emits segments on natural silence pauses,
/// and caps continuous speech length for responsive live transcription.
/// </summary>
public sealed class VoiceActivityChunker
{
    private readonly int _sampleRate;
    private readonly float _vadThreshold;
    private readonly int _silenceSamplesNeeded;
    private readonly int _minSpeechSamples;
    private readonly int _maxChunkSamples;
    private readonly int _preRollMaxSamples;

    private readonly Queue<float> _preRoll;
    private readonly List<float> _activeBuffer = [];
    private readonly float[] _meterHistory = new float[24];
    private int _meterCursor;

    private bool _inSpeech;
    private int _trailingSilenceSamples;
    private long _totalSamplesProcessed;
    private long _chunkStartSample;

    public float CurrentRms { get; private set; }
    public float CurrentPeak { get; private set; }
    public bool IsSpeechActive => _inSpeech;
    public TimeSpan ActiveSpeechDuration =>
        TimeSpan.FromSeconds((double)_activeBuffer.Count / _sampleRate);

    public VoiceActivityChunker(
        int sampleRate = AudioDecoder.TargetSampleRate,
        float vadThreshold = 0.015f,
        int silenceMs = 700,
        int minSpeechMs = 450,
        int maxChunkSeconds = 12,
        int preRollMs = 300)
    {
        _sampleRate = sampleRate;
        _vadThreshold = Math.Clamp(vadThreshold, 0.0005f, 0.5f);
        _silenceSamplesNeeded = Math.Max(1, sampleRate * silenceMs / 1000);
        _minSpeechSamples = Math.Max(1, sampleRate * minSpeechMs / 1000);
        _maxChunkSamples = Math.Max(_minSpeechSamples, sampleRate * maxChunkSeconds);
        _preRollMaxSamples = Math.Max(0, sampleRate * preRollMs / 1000);
        _preRoll = new Queue<float>(_preRollMaxSamples + 1024);
    }

    public float[] GetMeterLevels()
    {
        var ordered = new float[_meterHistory.Length];
        for (var i = 0; i < _meterHistory.Length; i++)
            ordered[i] = _meterHistory[(_meterCursor + i) % _meterHistory.Length];
        return ordered;
    }

    public IReadOnlyList<SpeechChunk> PushSamples(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
            return [];

        var emitted = new List<SpeechChunk>();

        // Process in 50 ms frames so VAD decisions are snappy regardless of capture buffer size.
        var frameSize = Math.Max(160, _sampleRate / 20);
        var offset = 0;
        while (offset < samples.Length)
        {
            var len = Math.Min(frameSize, samples.Length - offset);
            var frame = samples.Slice(offset, len);
            ProcessFrame(frame, emitted);
            offset += len;
        }

        return emitted;
    }

    public SpeechChunk? Flush()
    {
        if (!_inSpeech || _activeBuffer.Count < _minSpeechSamples)
        {
            ResetActive();
            return null;
        }

        var chunk = CreateChunk();
        ResetActive();
        return chunk;
    }

    private void ProcessFrame(ReadOnlySpan<float> frame, List<SpeechChunk> emitted)
    {
        double sumSq = 0;
        var peak = 0f;
        for (var i = 0; i < frame.Length; i++)
        {
            var s = frame[i];
            sumSq += s * s;
            var abs = Math.Abs(s);
            if (abs > peak)
                peak = abs;
        }

        var rms = (float)Math.Sqrt(sumSq / frame.Length);
        CurrentRms = rms;
        CurrentPeak = peak;

        // Visual meter normalization (compressed dB-like curve so quiet speech still animates nicely)
        var normalized = (float)Math.Clamp(Math.Sqrt(rms * 14.0), 0.0, 1.0);
        _meterHistory[_meterCursor] = normalized;
        _meterCursor = (_meterCursor + 1) % _meterHistory.Length;

        var frameIsSpeech = rms >= _vadThreshold;

        if (!_inSpeech)
        {
            if (frameIsSpeech)
            {
                _inSpeech = true;
                _trailingSilenceSamples = 0;
                _chunkStartSample = Math.Max(0, _totalSamplesProcessed - _preRoll.Count);
                while (_preRoll.Count > 0)
                    _activeBuffer.Add(_preRoll.Dequeue());
                AppendToActive(frame);
            }
            else
            {
                AppendToPreRoll(frame);
            }
        }
        else
        {
            AppendToActive(frame);
            if (frameIsSpeech)
            {
                _trailingSilenceSamples = 0;
            }
            else
            {
                _trailingSilenceSamples += frame.Length;
            }

            if (_activeBuffer.Count >= _maxChunkSamples)
            {
                emitted.Add(CreateChunk());
                ResetActive();
            }
            else if (_trailingSilenceSamples >= _silenceSamplesNeeded)
            {
                if (_activeBuffer.Count - _trailingSilenceSamples >= _minSpeechSamples)
                    emitted.Add(CreateChunk());
                ResetActive();
            }
        }

        _totalSamplesProcessed += frame.Length;
    }

    private void AppendToPreRoll(ReadOnlySpan<float> frame)
    {
        if (_preRollMaxSamples == 0)
            return;

        for (var i = 0; i < frame.Length; i++)
        {
            _preRoll.Enqueue(frame[i]);
            while (_preRoll.Count > _preRollMaxSamples)
                _preRoll.Dequeue();
        }
    }

    private void AppendToActive(ReadOnlySpan<float> frame)
    {
        for (var i = 0; i < frame.Length; i++)
            _activeBuffer.Add(frame[i]);
    }

    private SpeechChunk CreateChunk()
    {
        var arr = _activeBuffer.ToArray();
        return new SpeechChunk(
            Samples: arr,
            StartOffset: TimeSpan.FromSeconds((double)_chunkStartSample / _sampleRate),
            Duration: TimeSpan.FromSeconds((double)arr.Length / _sampleRate));
    }

    private void ResetActive()
    {
        _inSpeech = false;
        _trailingSilenceSamples = 0;
        _activeBuffer.Clear();
    }
}
