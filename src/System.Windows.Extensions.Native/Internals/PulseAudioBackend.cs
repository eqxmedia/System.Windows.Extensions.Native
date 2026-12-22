#if !BROWSER
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace System.Media.Internals;

internal sealed unsafe class PulseAudioBackend : IAudioBackend
{
    private const int PaStreamPlayback = 1;

    private const int PaSampleU8 = 0;
    private const int PaSampleS16Le = 3;
    private const int PaSampleFloat32Le = 5;
    private const int PaSampleS32Le = 7;
    private const int PaSampleS24Le = 9;

    private static readonly PulseSimpleApi? s_api = PulseSimpleApi.TryLoad();
    private static readonly string s_applicationName = ResolveApplicationName();
    private static int s_pulsePropsConfigured;

    private readonly PulseSimpleApi? _api;
    private readonly Lazy<bool> _isServerReachable;

    public PulseAudioBackend()
        : this(s_api)
    {
    }

    internal PulseAudioBackend(PulseSimpleApi? api)
    {
        _api = api;
        _isServerReachable = new Lazy<bool>(() => ProbeServer(_api));
    }

    internal bool IsAvailable => _api is not null && _isServerReachable.Value;

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        if (_api is null)
        {
            return NullAudioPlayback.Instance;
        }

        var playback = new PulsePlayback(_api, wav, loop);
        playback.StartAsync();
        return playback;
    }

    public void PlaySync(WavAudioData wav)
    {
        if (_api is null)
        {
            return;
        }

        using var playback = new PulsePlayback(_api, wav, loop: false);
        playback.RunBlocking();
    }

    public void PlaySystemSound(SystemSoundKind kind)
    {
        if (_api is null)
        {
            return;
        }

        WavAudioData tone = SystemSoundSynthesizer.Synthesize(kind);
        Play(tone, loop: false);
    }

    private static bool ProbeServer(PulseSimpleApi? api)
    {
        if (api is null)
        {
            return false;
        }

        var spec = new PaSampleSpec
        {
            Format = PaSampleS16Le,
            Rate = 44100,
            Channels = 2,
        };

        nint handle = OpenStream(api, ref spec);
        if (handle == 0)
        {
            return false;
        }

        api.SimpleFree(handle);
        return true;
    }

    private static string ResolveApplicationName()
    {
        try
        {
            Assembly? entry = Assembly.GetEntryAssembly();
            string? product = entry?.GetCustomAttribute<AssemblyProductAttribute>()?.Product;
            if (!string.IsNullOrWhiteSpace(product))
            {
                return product.Trim();
            }

            string? asmName = entry?.GetName().Name;
            if (!string.IsNullOrWhiteSpace(asmName))
            {
                return asmName.Trim();
            }

            string processName = Process.GetCurrentProcess().ProcessName;
            if (!string.IsNullOrWhiteSpace(processName))
            {
                return processName.Trim();
            }
        }
        catch
        {
            // Fall back to default label if process or assembly metadata is unavailable.
        }

        return "System.Media";
    }

    private static void EnsureDefaultPulseIconProperty()
    {
        if (Interlocked.Exchange(ref s_pulsePropsConfigured, 1) != 0)
        {
            return;
        }

        try
        {
            string? existing = Environment.GetEnvironmentVariable("PULSE_PROP");
            if (!string.IsNullOrEmpty(existing)
                && existing.Contains("application.icon_name=", StringComparison.Ordinal))
            {
                return;
            }

            string? asmName = Assembly.GetEntryAssembly()?.GetName().Name;
            if (string.IsNullOrWhiteSpace(asmName))
            {
                return;
            }

            string iconName = asmName.Trim().ToLowerInvariant().Replace('"', '_');
            string entry = $"application.icon_name=\"{iconName}\"";
            string updated = string.IsNullOrWhiteSpace(existing) ? entry : $"{existing} {entry}";
            Environment.SetEnvironmentVariable("PULSE_PROP", updated);
            SetNativeEnv("PULSE_PROP", updated);
        }
        catch
        {
            // Ignore environment configuration failures in restricted environments.
        }
    }

    private static void SetNativeEnv(string name, string value)
    {
        nint lib = 0;
        bool loaded = OperatingSystem.IsFreeBSD()
            ? (NativeLibrary.TryLoad("libc.so.7", out lib) || NativeLibrary.TryLoad("libc.so", out lib))
            : (NativeLibrary.TryLoad("libc.so.6", out lib) || NativeLibrary.TryLoad("libc.so", out lib));

        if (!loaded || !NativeLibrary.TryGetExport(lib, "setenv", out nint setenvPtr))
        {
            return;
        }

        var setenv = (delegate* unmanaged[Cdecl]<nint, nint, int, int>)setenvPtr;
        nint namePtr = Marshal.StringToCoTaskMemUTF8(name);
        nint valuePtr = Marshal.StringToCoTaskMemUTF8(value);
        try
        {
            setenv(namePtr, valuePtr, 1);
        }
        finally
        {
            Marshal.FreeCoTaskMem(valuePtr);
            Marshal.FreeCoTaskMem(namePtr);
        }
    }

    private static nint OpenStream(PulseSimpleApi api, ref PaSampleSpec spec)
    {
        EnsureDefaultPulseIconProperty();

        nint appNamePtr = Marshal.StringToCoTaskMemUTF8(s_applicationName);
        nint streamNamePtr = Marshal.StringToCoTaskMemUTF8("Playback");
        try
        {
            int error = 0;
            fixed (PaSampleSpec* specPtr = &spec)
            {
                return api.SimpleNew(
                    0,
                    appNamePtr,
                    PaStreamPlayback,
                    0,
                    streamNamePtr,
                    specPtr,
                    0,
                    null,
                    &error);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(streamNamePtr);
            Marshal.FreeCoTaskMem(appNamePtr);
        }
    }

    private static int ResolvePulseFormat(WavAudioData wav)
    {
        if (wav.IsIeeeFloat && wav.BitsPerSample == 32)
        {
            return PaSampleFloat32Le;
        }

        return wav.BitsPerSample switch
        {
            8 => PaSampleU8,
            16 => PaSampleS16Le,
            24 => PaSampleS24Le,
            32 => PaSampleS32Le,
            _ => -1,
        };
    }

    private sealed class PulsePlayback(PulseSimpleApi api, WavAudioData wav, bool loop) : IAudioPlayback
    {
        private static ulong s_threadSeq;

        private volatile bool _stopped;
        private int _disposed;

        public void StartAsync()
        {
            ulong seq = Interlocked.Increment(ref s_threadSeq);
            var thread = new Thread(RunBlocking)
            {
                Name = $"EQXMedia.System.Windows.Extensions.Native.PulseAudio#{seq}",
                IsBackground = true,
            };
            thread.Start();
        }

        public void RunBlocking()
        {
            if (_stopped || wav.DataLength <= 0 || wav.Channels is 0 or > 32)
            {
                return;
            }

            int format = ResolvePulseFormat(wav);
            if (format < 0)
            {
                return;
            }

            var spec = new PaSampleSpec
            {
                Format = format,
                Rate = (uint)wav.SampleRate,
                Channels = (byte)wav.Channels,
            };

            int bytesPerFrame = wav.BlockAlign;
            int chunkFrames = Math.Max(512, wav.SampleRate / 25); // ~40ms chunks for responsive Stop()
            uint chunkBytes = (uint)(chunkFrames * bytesPerFrame);

            // Pass null buffer attributes so PulseAudio / PipeWire / xrdp-sink negotiates
            // sink-appropriate latency instead of stalling on undersized tlength values.
            nint handle = OpenStream(api, ref spec);
            if (handle == 0)
            {
                return;
            }

            if (_stopped)
            {
                api.SimpleFree(handle);
                return;
            }

            try
            {
                int error = 0;
                int totalBytes = wav.DataLength;

                fixed (byte* basePtr = wav.RawWavBytes)
                {
                    byte* dataStart = basePtr + wav.DataOffset;
                    do
                    {
                        int byteOffset = 0;
                        while (!_stopped && byteOffset < totalBytes)
                        {
                            int bytesToWrite = Math.Min((int)chunkBytes, totalBytes - byteOffset);
                            if (api.SimpleWrite(handle, dataStart + byteOffset, (nuint)bytesToWrite, &error) < 0)
                            {
                                return;
                            }

                            byteOffset += bytesToWrite;
                        }
                    }
                    while (loop && !_stopped);
                }

                if (_stopped)
                {
                    api.SimpleFlush(handle, &error);
                }
                else
                {
                    api.SimpleDrain(handle, &error);
                }
            }
            finally
            {
                api.SimpleFree(handle);
            }
        }

        public void Stop()
        {
            _stopped = true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Stop();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PaSampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PaBufferAttr
    {
        public uint MaxLength;
        public uint TargetLength;
        public uint PreBuf;
        public uint MinReq;
        public uint FragSize;
    }

    internal sealed class PulseSimpleApi
    {
        public delegate* unmanaged[Cdecl]<nint, nint, int, nint, nint, PaSampleSpec*, nint, PaBufferAttr*, int*, nint> SimpleNew;
        public delegate* unmanaged[Cdecl]<nint, void*, nuint, int*, int> SimpleWrite;
        public delegate* unmanaged[Cdecl]<nint, int*, int> SimpleDrain;
        public delegate* unmanaged[Cdecl]<nint, int*, int> SimpleFlush;
        public delegate* unmanaged[Cdecl]<nint, void> SimpleFree;

        public static PulseSimpleApi? TryLoad()
        {
            if (!NativeLibrary.TryLoad("libpulse-simple.so.0", out nint lib)
                && !NativeLibrary.TryLoad("libpulse-simple.so", out lib))
            {
                return null;
            }

            if (!NativeLibrary.TryGetExport(lib, "pa_simple_new", out nint simpleNew)
                || !NativeLibrary.TryGetExport(lib, "pa_simple_write", out nint simpleWrite)
                || !NativeLibrary.TryGetExport(lib, "pa_simple_drain", out nint simpleDrain)
                || !NativeLibrary.TryGetExport(lib, "pa_simple_flush", out nint simpleFlush)
                || !NativeLibrary.TryGetExport(lib, "pa_simple_free", out nint simpleFree))
            {
                return null;
            }

            return new PulseSimpleApi
            {
                SimpleNew = (delegate* unmanaged[Cdecl]<nint, nint, int, nint, nint, PaSampleSpec*, nint, PaBufferAttr*, int*, nint>)simpleNew,
                SimpleWrite = (delegate* unmanaged[Cdecl]<nint, void*, nuint, int*, int>)simpleWrite,
                SimpleDrain = (delegate* unmanaged[Cdecl]<nint, int*, int>)simpleDrain,
                SimpleFlush = (delegate* unmanaged[Cdecl]<nint, int*, int>)simpleFlush,
                SimpleFree = (delegate* unmanaged[Cdecl]<nint, void>)simpleFree,
            };
        }
    }
}
#endif
