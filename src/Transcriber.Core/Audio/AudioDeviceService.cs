using NAudio.CoreAudioApi;

namespace Transcriber.Audio;

public sealed record AudioDeviceInfo(
    int Index,
    string Id,
    string Name,
    bool IsDefault,
    bool IsLoopback);

public static class AudioDeviceService
{
    public static IReadOnlyList<AudioDeviceInfo> ListCaptureDevices()
    {
        var results = new List<AudioDeviceInfo>();
        using var enumerator = new MMDeviceEnumerator();

        string? defaultId = null;
        try
        {
            using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            defaultId = def.ID;
        }
        catch
        {
            // No default capture device present
        }

        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
        for (var i = 0; i < devices.Count; i++)
        {
            using var dev = devices[i];
            results.Add(new AudioDeviceInfo(
                Index: i,
                Id: dev.ID,
                Name: dev.FriendlyName,
                IsDefault: dev.ID == defaultId,
                IsLoopback: false));
        }

        return results;
    }

    public static IReadOnlyList<AudioDeviceInfo> ListLoopbackDevices()
    {
        var results = new List<AudioDeviceInfo>();
        using var enumerator = new MMDeviceEnumerator();

        string? defaultId = null;
        try
        {
            using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            defaultId = def.ID;
        }
        catch
        {
            // No default render device present
        }

        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        for (var i = 0; i < devices.Count; i++)
        {
            using var dev = devices[i];
            results.Add(new AudioDeviceInfo(
                Index: i,
                Id: dev.ID,
                Name: dev.FriendlyName,
                IsDefault: dev.ID == defaultId,
                IsLoopback: true));
        }

        return results;
    }

    public static MMDevice GetCaptureDevice(int? deviceIndex, bool loopback)
    {
        using var enumerator = new MMDeviceEnumerator();
        var flow = loopback ? DataFlow.Render : DataFlow.Capture;
        var role = loopback ? Role.Multimedia : Role.Communications;

        if (deviceIndex is null)
            return enumerator.GetDefaultAudioEndpoint(flow, role);

        var devices = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
        if (deviceIndex.Value < 0 || deviceIndex.Value >= devices.Count)
            throw new ArgumentOutOfRangeException(
                nameof(deviceIndex),
                $"Invalid device index {deviceIndex.Value}. Run 'transcribe devices' to see valid indices (0..{Math.Max(0, devices.Count - 1)}).");

        var selected = devices[deviceIndex.Value];
        for (var i = 0; i < devices.Count; i++)
        {
            if (i != deviceIndex.Value)
                devices[i].Dispose();
        }
        return selected;
    }
}
