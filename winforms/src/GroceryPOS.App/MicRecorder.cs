using NAudio.Wave;

namespace GroceryPOS.App;

/// <summary>
/// Records one spoken name from the Windows default microphone (the headset): 16 kHz mono 16-bit, the format Google
/// speech wants. Stops by itself 0.8 s after the speaking ends, after 4 s if nothing is said, at 8 s at most, or on Stop().
/// </summary>
sealed class MicRecorder : IDisposable
{
    readonly WaveInEvent _in = new() { DeviceNumber = -1, WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 100 };
    readonly MemoryStream _pcm = new();
    readonly TaskCompletionSource<byte[]> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool _spoke; int _quiet, _buffers;
    /// <summary>Loud enough to count as speech (0..32767 average level of a 100 ms piece).</summary>
    const int SpeechLevel = 700;

    public bool Recording { get; private set; }

    public Task<byte[]> RecordAsync()
    {
        if (VoiceSearch.MicCount() == 0) throw new InvalidOperationException(VoiceSearch.NoMic);
        _in.DataAvailable += (_, e) =>
        {
            _pcm.Write(e.Buffer, 0, e.BytesRecorded);
            long sum = 0; int n = e.BytesRecorded / 2;
            for (int i = 0; i + 1 < e.BytesRecorded; i += 2) sum += Math.Abs((int)BitConverter.ToInt16(e.Buffer, i));
            var level = n == 0 ? 0 : sum / n;
            _buffers++;
            if (level >= SpeechLevel) { _spoke = true; _quiet = 0; } else if (_spoke) _quiet++;
            if ((_spoke && _quiet >= 8) || (!_spoke && _buffers >= 40) || _buffers >= 80) Stop();
        };
        _in.RecordingStopped += (_, e) =>
        {
            Recording = false;
            if (e.Exception != null) _done.TrySetException(new InvalidOperationException("Microphone problem: " + e.Exception.Message));
            else _done.TrySetResult(_spoke ? _pcm.ToArray() : []);
        };
        try { _in.StartRecording(); }
        catch (Exception ex) { throw new InvalidOperationException(VoiceSearch.NoMic + " (" + ex.Message + ")"); }
        Recording = true;
        return _done.Task;
    }

    public void Stop() { if (Recording) { Recording = false; _in.StopRecording(); } }
    public void Dispose() { try { _in.StopRecording(); } catch { } _in.Dispose(); }
}
