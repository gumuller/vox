using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Transcriber.Audio;

public sealed record DecodedAudio(
    float[] Samples,
    TimeSpan Duration,
    int SourceSampleRate,
    int SourceChannels,
    string SourceFormat);

public static class AudioDecoder
{
    public const int TargetSampleRate = 16000;

    public static DecodedAudio DecodeFile(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Audio file not found: {filePath}", filePath);

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".wav")
        {
            try
            {
                return DecodeWithWaveFileReader(filePath);
            }
            catch
            {
                // Fall back to MediaFoundation for exotic WAV encodings
            }
        }

        return DecodeWithMediaFoundation(filePath);
    }

    private static DecodedAudio DecodeWithWaveFileReader(string filePath)
    {
        using var reader = new WaveFileReader(filePath);
        var srcRate = reader.WaveFormat.SampleRate;
        var srcChannels = reader.WaveFormat.Channels;
        var encoding = reader.WaveFormat.Encoding.ToString();

        ISampleProvider provider;
        WaveStream? pcmStream = null;
        try
        {
            if (reader.WaveFormat.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat)
            {
                provider = reader.ToSampleProvider();
            }
            else
            {
                pcmStream = WaveFormatConversionStream.CreatePcmStream(reader);
                provider = pcmStream.ToSampleProvider();
            }

            var samples = ResampleTo16kMono(provider);
            var duration = TimeSpan.FromSeconds((double)samples.Length / TargetSampleRate);
            return new DecodedAudio(samples, duration, srcRate, srcChannels, $"WAV ({encoding})");
        }
        finally
        {
            pcmStream?.Dispose();
        }
    }

    private static DecodedAudio DecodeWithMediaFoundation(string filePath)
    {
        using var reader = new MediaFoundationReader(filePath);
        var srcRate = reader.WaveFormat.SampleRate;
        var srcChannels = reader.WaveFormat.Channels;
        var ext = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant();
        var samples = ResampleTo16kMono(reader.ToSampleProvider());
        var duration = TimeSpan.FromSeconds((double)samples.Length / TargetSampleRate);
        return new DecodedAudio(samples, duration, srcRate, srcChannels, string.IsNullOrEmpty(ext) ? "MediaFoundation" : ext);
    }

    public static float[] ResampleTo16kMono(ISampleProvider source)
    {
        ISampleProvider mono = source.WaveFormat.Channels switch
        {
            1 => source,
            2 => new StereoToMonoSampleProvider(source) { LeftVolume = 0.5f, RightVolume = 0.5f },
            _ => new MultiChannelToMonoSampleProvider(source)
        };

        ISampleProvider resampled = mono.WaveFormat.SampleRate == TargetSampleRate
            ? mono
            : new WdlResamplingSampleProvider(mono, TargetSampleRate);

        var output = new List<float>(TargetSampleRate * 10);
        var buffer = new float[TargetSampleRate];
        int read;
        while ((read = resampled.Read(buffer.AsSpan())) > 0)
        {
            for (var i = 0; i < read; i++)
                output.Add(buffer[i]);
        }

        return [.. output];
    }

    /// <summary>
    /// Converts interleaved raw capture bytes (IEEE float or 16/24/32-bit PCM) into 16 kHz mono float32 samples.
    /// </summary>
    public static float[] ConvertBufferTo16kMono(
        byte[] buffer,
        int bytesRecorded,
        WaveFormat format)
    {
        var channels = Math.Max(1, format.Channels);
        var bytesPerSample = format.BitsPerSample / 8;
        if (bytesPerSample <= 0)
            return [];

        var frameBytes = bytesPerSample * channels;
        var frameCount = bytesRecorded / frameBytes;
        if (frameCount <= 0)
            return [];

        var mono = new float[frameCount];
        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                      (format is WaveFormatExtensible ext && ext.SubFormat == NAudio.MediaFoundation.AudioSubtypes.MFAudioFormat_Float);

        for (var f = 0; f < frameCount; f++)
        {
            var sum = 0f;
            var frameOffset = f * frameBytes;
            for (var c = 0; c < channels; c++)
            {
                var offset = frameOffset + c * bytesPerSample;
                float sample = isFloat && bytesPerSample == 4
                    ? BitConverter.ToSingle(buffer, offset)
                    : bytesPerSample switch
                    {
                        2 => BitConverter.ToInt16(buffer, offset) / 32768f,
                        3 => ((sbyte)buffer[offset + 2] << 16 | buffer[offset + 1] << 8 | buffer[offset]) / 8388608f,
                        4 => BitConverter.ToInt32(buffer, offset) / 2147483648f,
                        1 => (buffer[offset] - 128) / 128f,
                        _ => 0f
                    };
                sum += sample;
            }
            mono[f] = Math.Clamp(sum / channels, -1f, 1f);
        }

        return ResampleLinear(mono, format.SampleRate, TargetSampleRate);
    }

    internal static float[] ResampleLinear(float[] mono, int sourceRate, int targetRate)
    {
        if (mono.Length == 0 || sourceRate <= 0 || sourceRate == targetRate)
            return mono;

        // Exact integer downsampling (e.g. 48 kHz -> 16 kHz = 3:1) uses box averaging to suppress aliasing.
        if (sourceRate > targetRate && sourceRate % targetRate == 0)
        {
            var factor = sourceRate / targetRate;
            var outLen = mono.Length / factor;
            var result = new float[outLen];
            for (var i = 0; i < outLen; i++)
            {
                var sum = 0f;
                var start = i * factor;
                for (var k = 0; k < factor; k++)
                    sum += mono[start + k];
                result[i] = sum / factor;
            }
            return result;
        }

        var ratio = (double)sourceRate / targetRate;
        var targetLength = Math.Max(1, (int)Math.Floor(mono.Length / ratio));
        var output = new float[targetLength];
        for (var i = 0; i < targetLength; i++)
        {
            var pos = i * ratio;
            var idx = (int)pos;
            var frac = (float)(pos - idx);
            var s0 = mono[Math.Min(idx, mono.Length - 1)];
            var s1 = mono[Math.Min(idx + 1, mono.Length - 1)];
            output[i] = s0 + (s1 - s0) * frac;
        }
        return output;
    }

    private sealed class MultiChannelToMonoSampleProvider(ISampleProvider source) : ISampleProvider
    {
        private readonly int _channels = source.WaveFormat.Channels;
        private float[] _temp = [];

        public WaveFormat WaveFormat { get; } =
            WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

        public int Read(Span<float> buffer)
        {
            var needed = buffer.Length * _channels;
            if (_temp.Length < needed)
                _temp = new float[needed];

            var read = source.Read(_temp.AsSpan(0, needed));
            var frames = read / _channels;
            for (var f = 0; f < frames; f++)
            {
                var sum = 0f;
                var baseIdx = f * _channels;
                for (var c = 0; c < _channels; c++)
                    sum += _temp[baseIdx + c];
                buffer[f] = sum / _channels;
            }
            return frames;
        }
    }
}
