#if !BROWSER
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace System.Media.Internals;

[SuppressMessage("Security", "S6640:Make sure that using \"unsafe\" is safe here.", Justification = "Direct native C-ABI audio interop requires unmanaged pointers for zero-reflection NativeAOT compatibility.")]
internal sealed unsafe class OssAudioBackend : IAudioBackend
{
    private const int OWrOnly = 1;
    private const int AfmtS16Le = 0x00000010;

    // _IOWR('P', nr, int) is 0xC0045000 | nr on both FreeBSD and Linux.
    private const nuint SndCtlDspSpeed = 0xC0045002;
    private const nuint SndCtlDspSetFmt = 0xC0045005;
    private const nuint SndCtlDspChannels = 0xC0045006;

    // _IO('P', nr) uses IOC_VOID (0x20000000) on FreeBSD and 0 on Linux.
    private static readonly nuint s_sndCtlDspReset = OperatingSystem.IsFreeBSD() ? (nuint)0x20005000 : (nuint)0x00005000;
    private static readonly nuint s_sndCtlDspSync = OperatingSystem.IsFreeBSD() ? (nuint)0x20005001 : (nuint)0x00005001;

    private static readonly OssApi? s_api = OssApi.TryLoad();
    private static ulong s_threadSeq;

    private readonly OssApi? _api;
    private readonly Func<bool> _deviceExists;
    private readonly AudioMixer _mixer = new();
#if NET9_0_OR_GREATER
    private readonly Lock _streamLock = new();
#else
    private readonly object _streamLock = new();
#endif

    public OssAudioBackend()
        : this(s_api, static () => File.Exists("/dev/dsp"))
    {
    }

    internal OssAudioBackend(OssApi? api, Func<bool>? deviceExists = null)
    {
        _api = api;
        _deviceExists = deviceExists ?? (static () => File.Exists("/dev/dsp"));
    }

    internal bool IsAvailable => _api is not null && _deviceExists();

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        if (_api is null || !AudioMixerVoice.IsSupportedWav(wav))
        {
            return NullAudioPlayback.Instance;
        }

        var voice = new AudioMixerVoice(wav, loop);
        EnqueueVoice(voice);
        return voice;
    }

    public void PlaySync(WavAudioData wav)
    {
        if (_api is null || !AudioMixerVoice.IsSupportedWav(wav))
        {
            return;
        }

        using var voice = new AudioMixerVoice(wav, loop: false);
        EnqueueVoice(voice);
        voice.Wait();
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

    private void EnqueueVoice(AudioMixerVoice voice)
    {
        if (_mixer.Enqueue(voice))
        {
            ulong seq = Interlocked.Increment(ref s_threadSeq);
            var thread = new Thread(RunMixerLoop)
            {
                Name = $"EQXMedia.System.Windows.Extensions.Native.OSS#{seq}",
                IsBackground = true,
            };
            thread.Start();
        }
    }

    private void RunMixerLoop()
    {
        if (_api is null)
        {
            _mixer.FailAllVoices();
            return;
        }

        lock (_streamLock)
        {
            int fd;
            nint devPathPtr = Marshal.StringToHGlobalAnsi("/dev/dsp");
            try
            {
                fd = _api.Open(devPathPtr, OWrOnly);
            }
            finally
            {
                Marshal.FreeHGlobal(devPathPtr);
            }

            if (fd < 0)
            {
                _mixer.FailAllVoices();
                return;
            }

            bool anyStoppedByCaller = false;
            bool wroteAny = false;
            bool writeFailed = false;
            var mixBuffer = new float[AudioMixer.ChunkSamples];
            var pcmBuffer = new short[AudioMixer.ChunkSamples];

            try
            {
                if (!ConfigureDevice(_api, fd))
                {
                    writeFailed = true;
                    return;
                }

                int chunkBytes = pcmBuffer.Length * sizeof(short);

                while (true)
                {
                    bool hasChunk = _mixer.MixNextChunk(mixBuffer, AudioMixer.ChunkFrames, out bool stoppedInChunk);
                    anyStoppedByCaller |= stoppedInChunk;
                    if (!hasChunk)
                    {
                        break;
                    }

                    AudioMixer.ConvertFloatToInt16(mixBuffer, pcmBuffer);

                    fixed (short* pcmPtr = pcmBuffer)
                    {
                        if (!WriteAll(_api, fd, (byte*)pcmPtr, chunkBytes))
                        {
                            writeFailed = true;
                            break;
                        }
                    }

                    wroteAny = true;
                    _mixer.FinishChunk();
                }

                if (!writeFailed)
                {
                    if (anyStoppedByCaller)
                    {
                        _api.IoctlVoid(fd, s_sndCtlDspReset);
                    }
                    else if (wroteAny)
                    {
                        _api.IoctlVoid(fd, s_sndCtlDspSync);
                    }
                }
            }
            finally
            {
                _api.Close(fd);
                _mixer.CompleteDeferred();

                if (writeFailed)
                {
                    _mixer.FailAllVoices();
                }
            }
        }
    }

    private static bool ConfigureDevice(OssApi api, int fd)
    {
        // OSS requires setting format, channels, and sample rate in this exact order.
        int requestedFmt = AfmtS16Le;
        if (api.IoctlInt(fd, SndCtlDspSetFmt, &requestedFmt) < 0 || requestedFmt != AfmtS16Le)
        {
            return false;
        }

        int channels = AudioMixer.Channels;
        if (api.IoctlInt(fd, SndCtlDspChannels, &channels) < 0 || channels != AudioMixer.Channels)
        {
            return false;
        }

        int sampleRate = AudioMixer.SampleRate;
        return api.IoctlInt(fd, SndCtlDspSpeed, &sampleRate) >= 0 && sampleRate > 0;
    }

    private static bool WriteAll(OssApi api, int fd, byte* buffer, int length)
    {
        int writtenTotal = 0;
        while (writtenTotal < length)
        {
            nint written = api.Write(fd, buffer + writtenTotal, (nuint)(length - writtenTotal));
            if (written <= 0)
            {
                return false;
            }

            writtenTotal += (int)written;
        }

        return true;
    }

    internal sealed class OssApi
    {
        public delegate* unmanaged[Cdecl]<nint, int, int> Open;
        public delegate* unmanaged[Cdecl]<int, void*, nuint, nint> Write;
        public delegate* unmanaged[Cdecl]<int, nuint, int*, int> IoctlInt;
        public delegate* unmanaged[Cdecl]<int, nuint, int> IoctlVoid;
        public delegate* unmanaged[Cdecl]<int, int> Close;

        public static OssApi? TryLoad()
        {
            nint lib = 0;
            bool loaded = OperatingSystem.IsFreeBSD()
                ? (NativeLibrary.TryLoad("libc.so.7", out lib) || NativeLibrary.TryLoad("libc.so", out lib))
                : (NativeLibrary.TryLoad("libc.so.6", out lib) || NativeLibrary.TryLoad("libc.so", out lib));

            if (!loaded)
            {
                return null;
            }

            if (!NativeLibrary.TryGetExport(lib, "open", out nint open)
                || !NativeLibrary.TryGetExport(lib, "write", out nint write)
                || !NativeLibrary.TryGetExport(lib, "ioctl", out nint ioctl)
                || !NativeLibrary.TryGetExport(lib, "close", out nint close))
            {
                return null;
            }

            return new OssApi
            {
                Open = (delegate* unmanaged[Cdecl]<nint, int, int>)open,
                Write = (delegate* unmanaged[Cdecl]<int, void*, nuint, nint>)write,
                IoctlInt = (delegate* unmanaged[Cdecl]<int, nuint, int*, int>)ioctl,
                IoctlVoid = (delegate* unmanaged[Cdecl]<int, nuint, int>)ioctl,
                Close = (delegate* unmanaged[Cdecl]<int, int>)close,
            };
        }
    }
}
#endif
