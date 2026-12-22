#if !BROWSER
using System.Runtime.InteropServices;

namespace System.Media.Internals;

internal sealed unsafe class OssAudioBackend : IAudioBackend
{
    private const int OWrOnly = 1;

    private const int AfmtU8 = 0x00000008;
    private const int AfmtS16Le = 0x00000010;
    private const int AfmtS32Le = 0x00001000;
    private const int AfmtS24Le = 0x00008000;

    // _IOWR('P', nr, int) is 0xC0045000 | nr on both FreeBSD and Linux.
    private const nuint SndCtlDspSpeed = 0xC0045002;
    private const nuint SndCtlDspSetFmt = 0xC0045005;
    private const nuint SndCtlDspChannels = 0xC0045006;

    // _IO('P', nr) uses IOC_VOID (0x20000000) on FreeBSD and 0 on Linux.
    private static readonly nuint s_sndCtlDspReset = OperatingSystem.IsFreeBSD() ? (nuint)0x20005000 : (nuint)0x00005000;
    private static readonly nuint s_sndCtlDspSync = OperatingSystem.IsFreeBSD() ? (nuint)0x20005001 : (nuint)0x00005001;

    private static readonly OssApi? s_api = OssApi.TryLoad();

    private readonly OssApi? _api;
    private readonly Func<bool> _deviceExists;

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
        if (_api is null)
        {
            return NullAudioPlayback.Instance;
        }

        var playback = new OssPlayback(_api, wav, loop);
        playback.StartAsync();
        return playback;
    }

    public void PlaySync(WavAudioData wav)
    {
        if (_api is null)
        {
            return;
        }

        using var playback = new OssPlayback(_api, wav, loop: false);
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

    private static int ResolveOssFormat(WavAudioData wav, out bool convertFloatToS16)
    {
        if (wav.IsIeeeFloat && wav.BitsPerSample == 32)
        {
            convertFloatToS16 = true;
            return AfmtS16Le;
        }

        convertFloatToS16 = false;
        return wav.BitsPerSample switch
        {
            8 => AfmtU8,
            16 => AfmtS16Le,
            24 => AfmtS24Le,
            32 => AfmtS32Le,
            _ => -1,
        };
    }

    private sealed class OssPlayback(OssApi api, WavAudioData wav, bool loop) : IAudioPlayback
    {
        private static ulong s_threadSeq;

        private volatile bool _stopped;
        private int _disposed;

        public void StartAsync()
        {
            ulong seq = Interlocked.Increment(ref s_threadSeq);
            var thread = new Thread(RunBlocking)
            {
                Name = $"EQXMedia.System.Windows.Extensions.Native.OSS#{seq}",
                IsBackground = true,
            };
            thread.Start();
        }

        public void RunBlocking()
        {
            if (_stopped || wav.DataLength <= 0 || wav.Channels <= 0)
            {
                return;
            }

            int format = ResolveOssFormat(wav, out bool convertFloatToS16);
            if (format < 0)
            {
                return;
            }

            int fd;
            nint devPathPtr = Marshal.StringToHGlobalAnsi("/dev/dsp");
            try
            {
                fd = api.Open(devPathPtr, OWrOnly);
            }
            finally
            {
                Marshal.FreeHGlobal(devPathPtr);
            }

            if (fd < 0)
            {
                return;
            }

            if (_stopped)
            {
                api.Close(fd);
                return;
            }

            try
            {
                // OSS requires setting format, channels, and sample rate in this exact order.
                int requestedFmt = format;
                if (api.IoctlInt(fd, SndCtlDspSetFmt, &requestedFmt) < 0 || requestedFmt != format)
                {
                    return;
                }

                int channels = wav.Channels;
                if (api.IoctlInt(fd, SndCtlDspChannels, &channels) < 0 || channels != wav.Channels)
                {
                    return;
                }

                int sampleRate = wav.SampleRate;
                if (api.IoctlInt(fd, SndCtlDspSpeed, &sampleRate) < 0 || sampleRate <= 0)
                {
                    return;
                }

                int bytesPerFrame = wav.BlockAlign;
                int chunkFrames = Math.Max(256, wav.SampleRate / 50); // ~20ms chunks for responsive Stop()
                int chunkBytes = chunkFrames * bytesPerFrame;

                byte[]? pcm16Buffer = convertFloatToS16
                    ? new byte[chunkFrames * wav.Channels * sizeof(short)]
                    : null;

                fixed (byte* basePtr = wav.RawWavBytes)
                {
                    byte* dataStart = basePtr + wav.DataOffset;
                    int totalBytes = wav.DataLength;

                    do
                    {
                        int byteOffset = 0;
                        while (!_stopped && byteOffset < totalBytes)
                        {
                            int bytesToProcess = Math.Min(chunkBytes, totalBytes - byteOffset);
                            if (convertFloatToS16 && pcm16Buffer is not null)
                            {
                                int sampleCount = bytesToProcess / sizeof(float);
                                float* floatSrc = (float*)(dataStart + byteOffset);
                                fixed (byte* pcmDstBytes = pcm16Buffer)
                                {
                                    short* pcmDst = (short*)pcmDstBytes;
                                    for (int i = 0; i < sampleCount; i++)
                                    {
                                        float clamped = Math.Clamp(floatSrc[i], -1f, 1f);
                                        pcmDst[i] = (short)MathF.Round(clamped * short.MaxValue);
                                    }

                                    if (!WriteAll(fd, pcmDstBytes, sampleCount * sizeof(short)))
                                    {
                                        return;
                                    }
                                }
                            }
                            else
                            {
                                if (!WriteAll(fd, dataStart + byteOffset, bytesToProcess))
                                {
                                    return;
                                }
                            }

                            byteOffset += bytesToProcess;
                        }
                    }
                    while (loop && !_stopped);
                }

                if (_stopped)
                {
                    api.IoctlVoid(fd, s_sndCtlDspReset);
                }
                else
                {
                    api.IoctlVoid(fd, s_sndCtlDspSync);
                }
            }
            finally
            {
                api.Close(fd);
            }
        }

        private bool WriteAll(int fd, byte* buffer, int length)
        {
            int writtenTotal = 0;
            while (!_stopped && writtenTotal < length)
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
