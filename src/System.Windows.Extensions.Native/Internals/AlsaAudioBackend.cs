#if !BROWSER
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace System.Media.Internals;

[SuppressMessage("Security", "S6640:Make sure that using \"unsafe\" is safe here.", Justification = "Direct native C-ABI audio interop requires unmanaged pointers for zero-reflection NativeAOT compatibility.")]
internal sealed unsafe class AlsaAudioBackend : IAudioBackend
{
    private const int SndPcmStreamPlayback = 0;
    private const int SndPcmAccessRwInterleaved = 3;
    private const int SndPcmFormatS16Le = 2;

    private static readonly AlsaApi? s_api = AlsaApi.TryLoad();
    private static ulong s_threadSeq;

    private readonly AlsaApi? _api;
    private readonly AudioMixer _mixer = new();
#if NET9_0_OR_GREATER
    private readonly Lock _streamLock = new();
#else
    private readonly object _streamLock = new();
#endif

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
                Name = $"EQXMedia.System.Windows.Extensions.Native.ALSA#{seq}",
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
            nint handle = OpenDevice(_api);
            if (handle == 0)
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
                if (_api.PcmSetParams(
                        handle,
                        SndPcmFormatS16Le,
                        SndPcmAccessRwInterleaved,
                        AudioMixer.Channels,
                        AudioMixer.SampleRate,
                        1,
                        50000) < 0)
                {
                    writeFailed = true;
                    return;
                }

                while (true)
                {
                    bool hasChunk = _mixer.MixNextChunk(mixBuffer, AudioMixer.ChunkFrames, out bool stoppedInChunk);
                    anyStoppedByCaller |= stoppedInChunk;
                    if (!hasChunk)
                    {
                        break;
                    }

                    AudioMixer.ConvertFloatToInt16(mixBuffer, pcmBuffer);

                    if (!WritePcmChunk(_api, handle, pcmBuffer))
                    {
                        writeFailed = true;
                        break;
                    }

                    wroteAny = true;
                    _mixer.FinishChunk();
                }

                if (!writeFailed)
                {
                    if (anyStoppedByCaller)
                    {
                        _api.PcmDrop(handle);
                    }
                    else if (wroteAny)
                    {
                        _api.PcmDrain(handle);
                    }
                }
            }
            finally
            {
                _api.PcmClose(handle);
                _mixer.CompleteDeferred();

                if (writeFailed)
                {
                    _mixer.FailAllVoices();
                }
            }
        }
    }

    private static nint OpenDevice(AlsaApi api)
    {
        nint handle = 0;
        nint deviceNamePtr = Marshal.StringToHGlobalAnsi("default");
        try
        {
            return api.PcmOpen(&handle, deviceNamePtr, SndPcmStreamPlayback, 0) < 0 ? 0 : handle;
        }
        finally
        {
            Marshal.FreeHGlobal(deviceNamePtr);
        }
    }

    private static bool WritePcmChunk(AlsaApi api, nint handle, short[] pcmBuffer)
    {
        fixed (short* pcmPtr = pcmBuffer)
        {
            int frameOffset = 0;
            while (frameOffset < AudioMixer.ChunkFrames)
            {
                nint written = api.PcmWriteI(
                    handle,
                    pcmPtr + (frameOffset * AudioMixer.Channels),
                    (nuint)(AudioMixer.ChunkFrames - frameOffset));

                if (written < 0)
                {
                    if (api.PcmRecover(handle, (int)written, 1) < 0)
                    {
                        return false;
                    }

                    continue;
                }

                frameOffset += (int)written;
            }
        }

        return true;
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
