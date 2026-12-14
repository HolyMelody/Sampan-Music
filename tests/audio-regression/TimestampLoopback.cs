using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// Preserve the device-frame timeline. NAudio WasapiCapture's DataAvailable event
// omits device/QPC positions, so missing packets would otherwise shorten the WAV.
sealed class TimestampLoopback : IDisposable
{
    readonly MMDeviceEnumerator enumerator = new();
    readonly MMDevice device;
    readonly AudioClient client;
    readonly AutoResetEvent ready = new(false);
    readonly WaveFileWriter writer;
    readonly Thread worker;
    readonly List<Packet> packets = [];
    sealed record Packet(long Position, int Frames, long Qpc100ns, long GapFrames, string Flags, DateTimeOffset ObservedUtc);
    volatile bool stopping;
    long? origin, next;
    long frames, missingFrames, overlapFrames;
    int discontinuities, timestampErrors;
    Exception? failure;
    public WaveFormat WaveFormat { get; }
    public string DeviceName => device.FriendlyName;
    public TimestampLoopback(string path)
    {
        device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        client = device.AudioClient;
        var mixFormat = client.MixFormat;
        WaveFormat = mixFormat.AsStandardWaveFormat();
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback,
            0, 0, mixFormat, Guid.Empty);
        client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
        writer = new WaveFileWriter(path, WaveFormat);
        worker = new Thread(Capture) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
    }
    public void Start() { client.Start(); worker.Start(); }
    void Capture()
    {
        try
        {
            var capture = client.AudioCaptureClient;
            while (!stopping)
            {
                ready.WaitOne(250);
                Drain(capture);
            }
            Drain(capture);
        }
        catch (Exception ex) { failure = ex; }
    }
    void Drain(AudioCaptureClient capture)
    {
        while (capture.GetNextPacketSize() > 0)
        {
            var pointer = capture.GetBuffer(out int count, out var flags, out long position, out long qpc);
            try
            {
                long gap = next.HasValue ? position - next.Value : 0;
                bool initial = !origin.HasValue;
                origin ??= position;
                if ((flags & AudioClientBufferFlags.DataDiscontinuity) != 0 && !initial) discontinuities++;
                if ((flags & AudioClientBufferFlags.TimestampError) != 0) timestampErrors++;
                packets.Add(new Packet(position, count, qpc, gap, flags.ToString(), DateTimeOffset.UtcNow));
                if (gap > 0)
                {
                    missingFrames += gap;
                    WriteZeros(gap * WaveFormat.BlockAlign);
                    frames += gap;
                }
                if (gap < 0) overlapFrames -= gap;
                var data = new byte[count * WaveFormat.BlockAlign];
                if ((flags & AudioClientBufferFlags.Silent) == 0) Marshal.Copy(pointer, data, 0, data.Length);
                writer.Write(data, 0, data.Length);
                frames += count;
                next = position + count;
            }
            finally { capture.ReleaseBuffer(count); }
        }
    }
    void WriteZeros(long bytes)
    {
        byte[] zero = new byte[65536];
        while (bytes > 0) { int n = (int)Math.Min(bytes, zero.Length); writer.Write(zero, 0, n); bytes -= n; }
    }
    public object Finish(string directory)
    {
        stopping = true;
        if (!worker.Join(3000)) throw new TimeoutException("Loopback capture thread did not stop.");
        client.Stop();
        writer.Dispose();
        File.WriteAllText(Path.Combine(directory, "capture-packets.json"), JsonSerializer.Serialize(packets, new JsonSerializerOptions { WriteIndented = true }));
        return new { frames, bytes = frames * WaveFormat.BlockAlign, missingFrames, overlapFrames,
            discontinuities, timestampErrors, packetCount = packets.Count,
            timelineValid = failure is null && missingFrames == 0 && overlapFrames == 0 && discontinuities == 0 && timestampErrors == 0,
            failure = failure?.ToString(), originDeviceFrame = origin,
            note = "WAV preserves device-frame gaps as zero; any missing/discontinuous/timestamp-error packet invalidates continuity acceptance." };
    }
    public object BoundaryWindowIntegrity()
    {
        var local = packets.Where(p => origin.HasValue && (p.Position - origin.Value) / (double)WaveFormat.SampleRate is >= 1.7 and <= 2.35).ToArray();
        return new { startSeconds = 1.7, endSeconds = 2.35, packetCount = local.Length,
            missingFrames = local.Sum(p => Math.Max(0, p.GapFrames)),
            overlapFrames = local.Sum(p => Math.Max(0, -p.GapFrames)),
            discontinuities = local.Count(p => p.Flags.Contains("Discontinuity")),
            timestampErrors = local.Count(p => p.Flags.Contains("TimestampError")),
            valid = local.Length > 0 && local.All(p => p.GapFrames == 0 && p.Flags == "None") };
    }
    public void Dispose()
    {
        stopping = true;
        if (worker.IsAlive) worker.Join(3000);
        client.Stop(); writer.Dispose(); client.Dispose(); ready.Dispose(); device.Dispose(); enumerator.Dispose();
    }
}
