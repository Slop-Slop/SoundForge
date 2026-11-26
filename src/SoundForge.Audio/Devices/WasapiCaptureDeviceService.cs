using NAudio.CoreAudioApi;
using NAudio.Wave;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;

namespace SoundForge.Audio.Devices;

public interface ICaptureSession : IAsyncDisposable
{
    void Start();
    void StopCapture();
}

public interface IWasapiCaptureDeviceService : IAudioCaptureDeviceService
{
    Task<ICaptureSession> OpenCaptureAsync(string id, Action<ReadOnlySpan<byte>, WaveFormat> onData, Action<Exception?> onStopped, CancellationToken ct = default);
}

public sealed class WasapiCaptureDeviceService : IWasapiCaptureDeviceService
{
    public Task<IReadOnlyList<AudioDevice>> ListCaptureDevicesAsync(CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<AudioDevice>>(() =>
        {
            using var enumerator = new MMDeviceEnumerator();
            var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            var devices = new List<AudioDevice>(endpoints.Count);
            foreach (var endpoint in endpoints)
            {
                using (endpoint)
                {
                    devices.Add(new AudioDevice(endpoint.ID, endpoint.FriendlyName, endpoint.State == DeviceState.Active, AudioDeviceFlow.Capture));
                }
            }
            return devices;
        }, ct);

    public Task<AudioDevice?> GetDefaultCaptureDeviceAsync(CancellationToken ct = default) =>
        Task.Run<AudioDevice?>(() =>
        {
            using var enumerator = new MMDeviceEnumerator();
            try
            {
                using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                return endpoint.State == DeviceState.Active
                    ? new AudioDevice(endpoint.ID, endpoint.FriendlyName, true, AudioDeviceFlow.Capture)
                    : null;
            }
            catch
            {
                try
                {
                    using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                    return endpoint.State == DeviceState.Active
                        ? new AudioDevice(endpoint.ID, endpoint.FriendlyName, true, AudioDeviceFlow.Capture)
                        : null;
                }
                catch
                {
                    return null;
                }
            }
        }, ct);

    public Task<ICaptureSession> OpenCaptureAsync(
        string id,
        Action<ReadOnlySpan<byte>, WaveFormat> onData,
        Action<Exception?> onStopped,
        CancellationToken ct = default) =>
        Task.Run<ICaptureSession>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var enumerator = new MMDeviceEnumerator();
            MMDevice? device = null;
            WasapiRecorder? recorder = null;

            try
            {
                device = enumerator.GetDevice(id);
                if (device.State != DeviceState.Active)
                    throw new InvalidOperationException("The selected microphone device is unavailable.");

                recorder = new WasapiRecorderBuilder()
                    .WithDevice(device)
                    .WithSharedMode()
                    .WithEventSync()
                    .WithBufferLength(50)
                    .WithMmcssThreadPriority("Capture")
                    .Build();

                var format = recorder.WaveFormat;
                recorder.DataAvailable += (buffer, flags, devPos, qpcPos) =>
                {
                    onData(buffer, format);
                };

                recorder.RecordingStopped += (s, e) =>
                {
                    onStopped(e.Exception);
                };

                var session = new CaptureSession(enumerator, device, recorder);
                device = null;
                recorder = null;
                return (ICaptureSession)session;
            }
            catch
            {
                if (recorder is not null) recorder.DisposeAsync().AsTask().GetAwaiter().GetResult();
                device?.Dispose();
                enumerator.Dispose();
                throw;
            }
        }, ct);

    private sealed class CaptureSession(MMDeviceEnumerator enumerator, MMDevice device, WasapiRecorder recorder) : ICaptureSession
    {
        private int _disposed;

        public void Start() => recorder.StartRecording();
        public void StopCapture() => recorder.StopRecording();

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                await recorder.DisposeAsync();
            }
            finally
            {
                device.Dispose();
                enumerator.Dispose();
            }
        }
    }
}
