using System.Runtime.InteropServices;
using ThixPhoto.Core.Infrastructure;

namespace ThixPhoto.Core.Video.Playback;

/// <summary>
/// OpenAL Soft, loaded from <see cref="VideoSupport.LibraryFolder"/> (the about 25 functions the player needs, no Silk.NET), and the ONE device of the app:
/// stepping through many clips never opens and closes the system's sound (WASAPI, CoreAudio) each time. The device is opened by the first player that needs it
/// and kept; a device that went away (<c>ALC_EXT_disconnect</c>) is opened again by the next player, at most every 5 s.
/// </summary>
internal static unsafe class OpenAl
{
    public const int Gain = 0x100A;
    public const int SourceState = 0x1010;
    public const int Playing = 0x1012;
    public const int BuffersQueued = 0x1015;
    public const int BuffersProcessed = 0x1016;
    public const int SampleOffset = 0x1025;
    public const int FormatStereo16 = 0x1103;
    public const int SecOffsetLatencySoft = 0x1201;
    public const int Connected = 0x313;
    public const int DeviceSpecifier = 0x1005;

    /// <summary>The device's lock: every AL call of the outputs and the device's opening hold it.</summary>
    internal static readonly Lock Gate = new();
    private static IntPtr _library;
    private static IntPtr _device;
    private static IntPtr _context;
    private static long? _lastTry;
    private static string? _problem;

    public static delegate* unmanaged[Cdecl]<byte*, IntPtr> alcOpenDevice;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte> alcCloseDevice;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr> alcCreateContext;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> alcDestroyContext;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte> alcMakeContextCurrent;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, int*, void> alcGetIntegerv;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, byte> alcIsExtensionPresent;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, byte*> alcGetString;
    public static delegate* unmanaged[Cdecl]<byte*, byte> alIsExtensionPresent;
    public static delegate* unmanaged[Cdecl]<byte*, void*> alGetProcAddress;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> alGenSources;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> alDeleteSources;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> alGenBuffers;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> alDeleteBuffers;
    public static delegate* unmanaged[Cdecl]<uint, int, void*, int, int, void> alBufferData;
    public static delegate* unmanaged[Cdecl]<uint, int, uint*, void> alSourceQueueBuffers;
    public static delegate* unmanaged[Cdecl]<uint, int, uint*, void> alSourceUnqueueBuffers;
    public static delegate* unmanaged[Cdecl]<uint, void> alSourcePlay;
    public static delegate* unmanaged[Cdecl]<uint, void> alSourcePause;
    public static delegate* unmanaged[Cdecl]<uint, void> alSourceStop;
    public static delegate* unmanaged[Cdecl]<uint, void> alSourceRewind;
    public static delegate* unmanaged[Cdecl]<uint, int, int*, void> alGetSourcei;
    public static delegate* unmanaged[Cdecl]<uint, int, float, void> alSourcef;
    public static delegate* unmanaged[Cdecl]<int> alGetError;

    /// <summary><c>AL_SOFT_source_latency</c>: the offset in the queue and the device's latency in seconds (null: the extension is missing).</summary>
    public static delegate* unmanaged[Cdecl]<uint, int, double*, void> alGetSourcedvSOFT;

    /// <summary>Why there is no device (null while there is one).</summary>
    public static string? Problem => _problem;

    /// <summary>The device can tell it went away.</summary>
    public static bool CanTellDisconnect { get; private set; }

    /// <summary>When the device was opened (Stopwatch ticks; the A/V sync report lines a device's recording up with it).</summary>
    public static long OpenedAt { get; private set; }

    /// <summary>Counts the openings of the device: an output made on an earlier one makes no AL call (its ids may be another output's now).</summary>
    public static int Generation { get; private set; }

    /// <summary>As if the device had been opened again (tests: the outputs of before go quiet).</summary>
    internal static void NewGenerationForTests()
    {
        lock (Gate)
        {
            Generation++;
        }
    }

    /// <summary>The name of the device (the log).</summary>
    public static string DeviceName { get; private set; } = "";

    /// <summary>Opens the device (once; again after it went away). False: no sound here (<see cref="Problem"/>).</summary>
    public static bool EnsureDevice()
    {
        lock (Gate)
        {
            if (_device != IntPtr.Zero && IsConnected())
            {
                return true;
            }

            if (_lastTry is { } last && Environment.TickCount64 - last < 5000)
            {
                return false;
            }

            _lastTry = Environment.TickCount64;
            CloseDevice();
            try
            {
                Load();
                _device = alcOpenDevice(null);
                if (_device == IntPtr.Zero)
                {
                    return Fail("no sound device");
                }

                _context = alcCreateContext(_device, null);
                if (_context == IntPtr.Zero || alcMakeContextCurrent(_context) == 0)
                {
                    CloseDevice();
                    return Fail("no context");
                }

                fixed (byte* latency = "AL_SOFT_source_latency\0"u8)
                fixed (byte* disconnect = "ALC_EXT_disconnect\0"u8)
                fixed (byte* function = "alGetSourcedvSOFT\0"u8)
                {
                    alGetSourcedvSOFT = alIsExtensionPresent(latency) != 0 ? (delegate* unmanaged[Cdecl]<uint, int, double*, void>)alGetProcAddress(function) : null;
                    CanTellDisconnect = alcIsExtensionPresent(_device, disconnect) != 0;
                }

                Generation++;
                OpenedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                DeviceName = Marshal.PtrToStringUTF8((IntPtr)alcGetString(_device, DeviceSpecifier)) ?? "";
                _problem = null;
                Log.Info($"Video: sound through OpenAL \"{DeviceName}\" (latency {(alGetSourcedvSOFT is not null ? "known" : "unknown")})");
                return true;
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidOperationException)
            {
                return Fail(exception.Message);
            }
        }
    }

    /// <summary>The device is there (polled by the outputs every 500 ms).</summary>
    public static bool IsConnected()
    {
        if (_device == IntPtr.Zero)
        {
            return false;
        }

        if (!CanTellDisconnect)
        {
            return true;
        }

        var connected = 1;
        alcGetIntegerv(_device, Connected, 1, &connected);
        return connected != 0;
    }

    private static bool Fail(string reason)
    {
        if (_problem != reason)
        {
            Log.Warning($"Video: no sound ({reason})");
        }

        _problem = reason;
        return false;
    }

    private static void CloseDevice()
    {
        if (_context != IntPtr.Zero)
        {
            alcMakeContextCurrent(IntPtr.Zero);
            alcDestroyContext(_context);
            _context = IntPtr.Zero;
        }

        if (_device != IntPtr.Zero)
        {
            alcCloseDevice(_device);
            _device = IntPtr.Zero;
        }
    }

    private static void Load()
    {
        if (_library != IntPtr.Zero)
        {
            return;
        }

        var folder = VideoSupport.LibraryFolder ?? throw new InvalidOperationException("the video libraries are missing");
        var path = Path.Combine(folder, VideoSupport.OpenAlFileName);
        if (!File.Exists(path))
        {
            throw new DllNotFoundException($"{VideoSupport.OpenAlFileName} is missing in {folder}");
        }

        var library = NativeLibrary.Load(path);
        void* Get(string name) => (void*)NativeLibrary.GetExport(library, name);
        alcOpenDevice = (delegate* unmanaged[Cdecl]<byte*, IntPtr>)Get("alcOpenDevice");
        alcCloseDevice = (delegate* unmanaged[Cdecl]<IntPtr, byte>)Get("alcCloseDevice");
        alcCreateContext = (delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr>)Get("alcCreateContext");
        alcDestroyContext = (delegate* unmanaged[Cdecl]<IntPtr, void>)Get("alcDestroyContext");
        alcMakeContextCurrent = (delegate* unmanaged[Cdecl]<IntPtr, byte>)Get("alcMakeContextCurrent");
        alcGetIntegerv = (delegate* unmanaged[Cdecl]<IntPtr, int, int, int*, void>)Get("alcGetIntegerv");
        alcIsExtensionPresent = (delegate* unmanaged[Cdecl]<IntPtr, byte*, byte>)Get("alcIsExtensionPresent");
        alcGetString = (delegate* unmanaged[Cdecl]<IntPtr, int, byte*>)Get("alcGetString");
        alIsExtensionPresent = (delegate* unmanaged[Cdecl]<byte*, byte>)Get("alIsExtensionPresent");
        alGetProcAddress = (delegate* unmanaged[Cdecl]<byte*, void*>)Get("alGetProcAddress");
        alGenSources = (delegate* unmanaged[Cdecl]<int, uint*, void>)Get("alGenSources");
        alDeleteSources = (delegate* unmanaged[Cdecl]<int, uint*, void>)Get("alDeleteSources");
        alGenBuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)Get("alGenBuffers");
        alDeleteBuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)Get("alDeleteBuffers");
        alBufferData = (delegate* unmanaged[Cdecl]<uint, int, void*, int, int, void>)Get("alBufferData");
        alSourceQueueBuffers = (delegate* unmanaged[Cdecl]<uint, int, uint*, void>)Get("alSourceQueueBuffers");
        alSourceUnqueueBuffers = (delegate* unmanaged[Cdecl]<uint, int, uint*, void>)Get("alSourceUnqueueBuffers");
        alSourcePlay = (delegate* unmanaged[Cdecl]<uint, void>)Get("alSourcePlay");
        alSourcePause = (delegate* unmanaged[Cdecl]<uint, void>)Get("alSourcePause");
        alSourceStop = (delegate* unmanaged[Cdecl]<uint, void>)Get("alSourceStop");
        alSourceRewind = (delegate* unmanaged[Cdecl]<uint, void>)Get("alSourceRewind");
        alGetSourcei = (delegate* unmanaged[Cdecl]<uint, int, int*, void>)Get("alGetSourcei");
        alSourcef = (delegate* unmanaged[Cdecl]<uint, int, float, void>)Get("alSourcef");
        alGetError = (delegate* unmanaged[Cdecl]<int>)Get("alGetError");
        _library = library;
    }
}

/// <summary>
/// The player's sound through OpenAL Soft: a source on the app's one device with four buffers of 100 ms, filled from a queue by <see cref="Pump"/>. What is
/// heard (<see cref="PlayedFrames"/>) = the samples of the buffers played + the offset in the playing one − the device's latency
/// (<c>AL_SOFT_source_latency</c>; about 200 ms over Bluetooth), so the picture waits for the sound, not for the samples handed over. All calls come from the
/// player's thread and hold the device's lock; an output of a device that was opened again since (<see cref="OpenAl.Generation"/>) makes no AL call any more –
/// its source ids may be another player's now – and counts as lost.
/// </summary>
public sealed unsafe class OpenAlAudioOutput : IAudioOutput
{
    private const int BufferFrames = IAudioOutput.Rate / 10;
    private const int BufferCount = 4;

    private readonly int _generation;
    private readonly uint _source;
    private readonly uint[] _buffers = new uint[BufferCount];
    private readonly Queue<uint> _free = new();
    private readonly Queue<int> _bufferFrames = new();
    private readonly Queue<short[]> _pending = new();
    private readonly short[] _chunk = new short[BufferFrames * 2];
    private int _headOffset;
    private long _processedFrames;
    private long _queuedFrames;
    private long _lastPlayed;
    private long _lastCheck;
    private bool _playing;
    private bool _muted;
    private float _volume = 1;
    private bool _disposed;

    private OpenAlAudioOutput()
    {
        _generation = OpenAl.Generation;
        uint source;
        OpenAl.alGenSources(1, &source);
        _source = source;
        fixed (uint* buffers = _buffers)
        {
            OpenAl.alGenBuffers(BufferCount, buffers);
        }

        foreach (var buffer in _buffers)
        {
            _free.Enqueue(buffer);
        }

        if (OpenAl.alGetError() != 0)
        {
            DisposeUnlocked();
            throw new InvalidOperationException("OpenAL could not make a source");
        }
    }

    public bool HasDevice => true;

    public bool IsLost { get; private set; }

    /// <summary>Why the last <see cref="TryCreate"/> found no device (null: it found one).</summary>
    public static string? Problem => OpenAl.Problem;

    public long PlayedFrames
    {
        get
        {
            lock (OpenAl.Gate)
            {
                if (!Alive())
                {
                    return _lastPlayed;
                }

                var played = _processedFrames;
                if (_bufferFrames.Count > 0)
                {
                    if (OpenAl.alGetSourcedvSOFT is not null)
                    {
                        var values = stackalloc double[2];
                        OpenAl.alGetSourcedvSOFT(_source, OpenAl.SecOffsetLatencySoft, values);
                        played += (long)((values[0] - values[1]) * IAudioOutput.Rate);
                    }
                    else
                    {
                        int offset;
                        OpenAl.alGetSourcei(_source, OpenAl.SampleOffset, &offset);
                        played += offset;
                    }
                }

                // never back: a latency that grows (a device that changed) holds the clock instead of moving it back
                _lastPlayed = Math.Clamp(played, _lastPlayed, _queuedFrames);
                return _lastPlayed;
            }
        }
    }

    public long QueuedFrames => _queuedFrames - PlayedFrames;

    /// <summary>The output on the app's device, or null when there is none (the player then plays by the wall clock).</summary>
    public static IAudioOutput? TryCreate()
    {
        try
        {
            lock (OpenAl.Gate)
            {
                return OpenAl.EnsureDevice() ? new OpenAlAudioOutput() : null;
            }
        }
        catch (InvalidOperationException exception)
        {
            Log.Warning($"Video: {exception.Message}");
            return null;
        }
    }

    public void Queue(short[] samples)
    {
        if (samples.Length == 0)
        {
            return;
        }

        _pending.Enqueue(samples);
        _queuedFrames += samples.Length / 2;
    }

    public void Pump()
    {
        lock (OpenAl.Gate)
        {
            if (!Alive() || IsLost)
            {
                return;
            }

            if (Environment.TickCount64 - _lastCheck > 500)
            {
                _lastCheck = Environment.TickCount64;
                if (!OpenAl.IsConnected())
                {
                    IsLost = true;
                    Log.Warning("Video: the sound device went away");
                    return;
                }
            }

            int processed;
            OpenAl.alGetSourcei(_source, OpenAl.BuffersProcessed, &processed);
            for (; processed > 0 && _bufferFrames.Count > 0; processed--)
            {
                uint buffer;
                OpenAl.alSourceUnqueueBuffers(_source, 1, &buffer);
                _processedFrames += _bufferFrames.Dequeue();
                _free.Enqueue(buffer);
            }

            while (_free.Count > 0 && _pending.Count > 0)
            {
                var frames = Fill();
                var buffer = _free.Dequeue();
                fixed (short* data = _chunk)
                {
                    OpenAl.alBufferData(buffer, OpenAl.FormatStereo16, data, frames * 4, IAudioOutput.Rate);
                }

                OpenAl.alSourceQueueBuffers(_source, 1, &buffer);
                _bufferFrames.Enqueue(frames);
            }

            if (_playing && _bufferFrames.Count > 0)
            {
                int state;
                OpenAl.alGetSourcei(_source, OpenAl.SourceState, &state);
                if (state != OpenAl.Playing)
                {
                    // ran dry (or never started): on again with what is queued
                    OpenAl.alSourcePlay(_source);
                }
            }
        }
    }

    public void Play()
    {
        _playing = true;
        Pump();
        lock (OpenAl.Gate)
        {
            if (Alive() && _bufferFrames.Count > 0)
            {
                OpenAl.alSourcePlay(_source);
            }
        }
    }

    public void Pause()
    {
        _playing = false;
        lock (OpenAl.Gate)
        {
            if (Alive())
            {
                OpenAl.alSourcePause(_source);
            }
        }
    }

    public void Flush()
    {
        lock (OpenAl.Gate)
        {
            if (Alive())
            {
                OpenAl.alSourceStop(_source);
                int queued;
                OpenAl.alGetSourcei(_source, OpenAl.BuffersQueued, &queued);
                for (; queued > 0; queued--)
                {
                    uint buffer;
                    OpenAl.alSourceUnqueueBuffers(_source, 1, &buffer);
                    _free.Enqueue(buffer);
                }

                OpenAl.alSourceRewind(_source);
            }

            _bufferFrames.Clear();
            _pending.Clear();
            _headOffset = 0;
            _processedFrames = _queuedFrames = _lastPlayed = 0;
        }
    }

    public void SetVolume(float volume)
    {
        _volume = Math.Clamp(volume, 0, 1);
        ApplyGain();
    }

    public void SetMuted(bool muted)
    {
        _muted = muted;
        ApplyGain();
    }

    public void Dispose()
    {
        lock (OpenAl.Gate)
        {
            DisposeUnlocked();
        }
    }

    /// <summary>The device this output was made on is still the open one; else it is lost and calls nothing.</summary>
    private bool Alive()
    {
        if (_disposed)
        {
            return false;
        }

        if (_generation != OpenAl.Generation)
        {
            IsLost = true;
            return false;
        }

        return true;
    }

    private void DisposeUnlocked()
    {
        if (!Alive())
        {
            _disposed = true;
            return;
        }

        _disposed = true;
        OpenAl.alSourceStop(_source);
        var source = _source;
        OpenAl.alDeleteSources(1, &source);
        fixed (uint* buffers = _buffers)
        {
            OpenAl.alDeleteBuffers(BufferCount, buffers);
        }
    }

    private void ApplyGain()
    {
        lock (OpenAl.Gate)
        {
            if (Alive())
            {
                OpenAl.alSourcef(_source, OpenAl.Gain, _muted ? 0 : _volume * _volume);
            }
        }
    }

    /// <summary>Up to 100 ms of the queue into <see cref="_chunk"/>; the frames copied.</summary>
    private int Fill()
    {
        var filled = 0;
        while (filled < _chunk.Length && _pending.Count > 0)
        {
            var samples = _pending.Peek();
            var count = Math.Min(_chunk.Length - filled, samples.Length - _headOffset);
            Array.Copy(samples, _headOffset, _chunk, filled, count);
            filled += count;
            _headOffset += count;
            if (_headOffset >= samples.Length)
            {
                _pending.Dequeue();
                _headOffset = 0;
            }
        }

        return filled / 2;
    }
}
