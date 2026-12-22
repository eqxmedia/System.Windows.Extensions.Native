#if !BROWSER
using System.Runtime.InteropServices;

namespace System.Media.Internals;

internal sealed unsafe class AlsaAudioBackend : IAudioBackend
{
    private const int SndPcmStreamPlayback = 0;
    private const int SndPcmAccessRwInterleaved = 3;

    private const int SndPcmFormatU8 = 1;
    private const int SndPcmFormatS16Le = 2;
    private const int SndPcmFormatS32Le = 10;
    private const int SndPcmFormatFloatLe = 14;
    private const int SndPcmFormatS243Le = 32;

    private static readonly AlsaApi? s_api = AlsaApi.TryLoad();

    private readonly AlsaApi? _api;

    public AlsaAudioBackend()
        : this(s_api)
    {
    }

    internal AlsaAudioBackend(AlsaApi? api)
    {
        _api = api;
    }

    internal bool IsAvailable => _api is not null;

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        if (_api is null)
        {
            return NullAudioPlayback.Instance;
        }

        var playback = new AlsaPlayback(_api, wav, loop);
        playback.StartAsync();
        return playback;
    }

    public void PlaySync(WavAudioData wav)
    {
        if (_api is null)
        {
            return;
        }

        using var playback = new AlsaPlayback(_api, wav, loop: false);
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

    private static int ResolveAlsaFormat(WavAudioData wav)
    {
        if (wav.IsIeeeFloat && wav.BitsPerSample == 32)
        {
            return SndPcmFormatFloatLe;
        }

        return wav.BitsPerSample switch
        {
            8 => SndPcmFormatU8,
            16 => SndPcmFormatS16Le,
            24 => SndPcmFormatS243Le,
            32 => SndPcmFormatS32Le,
            _ => -1,
        };
    }

    private sealed class AlsaPlayback(AlsaApi api, WavAudioData wav, bool loop) : IAudioPlayback
    {
        private static ulong s_threadSeq;

        private volatile bool _stopped;
        private int _disposed;

        public void StartAsync()
        {
            ulong seq = Interlocked.Increment(ref s_threadSeq);
            var thread = new Thread(RunBlocking)
            {
                Name = $"EQXMedia.System.Windows.Extensions.Native.ALSA#{seq}",
                IsBackground = true,
            };
            thread.Start();
        }

        public void RunBlocking()
        {
            if (_stopped || wav.DataLength <= 0)
            {
                return;
            }

            int format = ResolveAlsaFormat(wav);
            if (format < 0)
            {
                return;
            }

            nint handle = 0;
            nint deviceNamePtr = Marshal.StringToHGlobalAnsi("default");
            try
            {
                if (api.PcmOpen(&handle, deviceNamePtr, SndPcmStreamPlayback, 0) < 0 || handle == 0)
                {
                    return;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(deviceNamePtr);
            }

            if (_stopped)
            {
                api.PcmClose(handle);
                return;
            }

            try
            {
                if (api.PcmSetParams(handle, format, SndPcmAccessRwInterleaved, wav.Channels, (uint)wav.SampleRate, 1, 50000) < 0)
                {
                    return;
                }

                int bytesPerFrame = wav.BlockAlign;
                int totalFrames = wav.DataLength / bytesPerFrame;
                int chunkFrames = Math.Max(256, wav.SampleRate / 50); // ~20ms chunks for responsive Stop()

                fixed (byte* basePtr = wav.RawWavBytes)
                {
                    byte* dataStart = basePtr + wav.DataOffset;
                    do
                    {
                        int frameOffset = 0;
                        while (!_stopped && frameOffset < totalFrames)
                        {
                            int framesToWrite = Math.Min(chunkFrames, totalFrames - frameOffset);
                            byte* chunkPtr = dataStart + (frameOffset * bytesPerFrame);
                            nint written = api.PcmWriteI(handle, chunkPtr, (nuint)framesToWrite);
                            if (written < 0)
                            {
                                if (api.PcmRecover(handle, (int)written, 1) < 0)
                                {
                                    return;
                                }

                                continue;
                            }

                            frameOffset += (int)written;
                        }
                    }
                    while (loop && !_stopped);
                }

                if (_stopped)
                {
                    api.PcmDrop(handle);
                }
                else
                {
                    api.PcmDrain(handle);
                }
            }
            finally
            {
                api.PcmClose(handle);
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

    internal sealed class AlsaApi
    {
        public delegate* unmanaged[Cdecl]<nint*, nint, int, int, int> PcmOpen;
        public delegate* unmanaged[Cdecl]<nint, int, int, uint, uint, int, uint, int> PcmSetParams;
        public delegate* unmanaged[Cdecl]<nint, void*, nuint, nint> PcmWriteI;
        public delegate* unmanaged[Cdecl]<nint, int, int, int> PcmRecover;
        public delegate* unmanaged[Cdecl]<nint, int> PcmDrain;
        public delegate* unmanaged[Cdecl]<nint, int> PcmDrop;
        public delegate* unmanaged[Cdecl]<nint, int> PcmClose;

        public static AlsaApi? TryLoad()
        {
            if (!NativeLibrary.TryLoad("libasound.so.2", out nint lib)
                && !NativeLibrary.TryLoad("libasound.so", out lib))
            {
                return null;
            }

            if (!NativeLibrary.TryGetExport(lib, "snd_pcm_open", out nint open)
                || !NativeLibrary.TryGetExport(lib, "snd_pcm_set_params", out nint setParams)
                || !NativeLibrary.TryGetExport(lib, "snd_pcm_writei", out nint writei)
                || !NativeLibrary.TryGetExport(lib, "snd_pcm_recover", out nint recover)
                || !NativeLibrary.TryGetExport(lib, "snd_pcm_drain", out nint drain)
                || !NativeLibrary.TryGetExport(lib, "snd_pcm_drop", out nint drop)
                || !NativeLibrary.TryGetExport(lib, "snd_pcm_close", out nint close))
            {
                return null;
            }

            return new AlsaApi
            {
                PcmOpen = (delegate* unmanaged[Cdecl]<nint*, nint, int, int, int>)open,
                PcmSetParams = (delegate* unmanaged[Cdecl]<nint, int, int, uint, uint, int, uint, int>)setParams,
                PcmWriteI = (delegate* unmanaged[Cdecl]<nint, void*, nuint, nint>)writei,
                PcmRecover = (delegate* unmanaged[Cdecl]<nint, int, int, int>)recover,
                PcmDrain = (delegate* unmanaged[Cdecl]<nint, int>)drain,
                PcmDrop = (delegate* unmanaged[Cdecl]<nint, int>)drop,
                PcmClose = (delegate* unmanaged[Cdecl]<nint, int>)close,
            };
        }
    }
}
#endif
