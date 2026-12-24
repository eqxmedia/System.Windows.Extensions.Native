#if !BROWSER
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace System.Media.Internals;

[SuppressMessage("Security", "S6640:Make sure that using \"unsafe\" is safe here.", Justification = "Direct native C-ABI audio interop requires unmanaged pointers for zero-reflection NativeAOT compatibility.")]
internal sealed unsafe class AndroidAudioBackend : IAudioBackend
{
    private const int AAudioDirectionOutput = 0;
    private const int AAudioFormatPcmFloat = 2;
    private const int AAudioSharingModeShared = 1;
    private const int AAudioPerformanceModeLowLatency = 12;
    private const int AAudioUsageGame = 14;
    private const int AAudioContentTypeSonification = 4;
    private const long WriteTimeoutNs = 100_000_000; // 100 ms

    private static readonly AAudioApi? s_api = AAudioApi.TryLoad();
    private static ulong s_threadSeq;

    private readonly AAudioApi? _api;
    private readonly AudioMixer _mixer = new();
#if NET9_0_OR_GREATER
    private readonly Lock _streamLock = new();
#else
    private readonly object _streamLock = new();
#endif

    public AndroidAudioBackend()
        : this(s_api)
    {
    }

    internal AndroidAudioBackend(AAudioApi? api)
    {
        _api = api;
    }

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
                Name = $"EQXMedia.System.Windows.Extensions.Native.AAudio#{seq}",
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
            nint stream = OpenStream(_api);
            if (stream == 0)
            {
                _mixer.FailAllVoices();
                return;
            }

            bool anyStoppedByCaller = false;
            bool wroteAny = false;
            bool writeFailed = false;
            var mixBuffer = new float[AudioMixer.ChunkSamples];

            try
            {
                if (_api.StreamRequestStart(stream) != 0)
                {
                    writeFailed = true;
                    return;
                }

                int bytesPerFrame = AudioMixer.Channels * sizeof(float);

                while (true)
                {
                    bool hasChunk = _mixer.MixNextChunk(mixBuffer, AudioMixer.ChunkFrames, out bool stoppedInChunk);
                    anyStoppedByCaller |= stoppedInChunk;
                    if (!hasChunk)
                    {
                        break;
                    }

                    fixed (float* bufPtr = mixBuffer)
                    {
                        if (!WriteFrames(_api, stream, bufPtr, AudioMixer.ChunkFrames, bytesPerFrame))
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
                        _api.StreamRequestPause(stream);
                        _api.StreamRequestFlush(stream);
                    }
                    else if (wroteAny)
                    {
                        _api.StreamRequestStop(stream);
                    }
                }
            }
            finally
            {
                _api.StreamClose(stream);
                _mixer.CompleteDeferred();

                if (writeFailed)
                {
                    _mixer.FailAllVoices();
                }
            }
        }
    }

    private static nint OpenStream(AAudioApi api)
    {
        nint builder = 0;
        if (api.CreateStreamBuilder(&builder) != 0 || builder == 0)
        {
            return 0;
        }

        try
        {
            api.BuilderSetDirection(builder, AAudioDirectionOutput);
            api.BuilderSetSampleRate(builder, AudioMixer.SampleRate);
            api.BuilderSetChannelCount(builder, AudioMixer.Channels);
            api.BuilderSetFormat(builder, AAudioFormatPcmFloat);
            api.BuilderSetSharingMode(builder, AAudioSharingModeShared);
            api.BuilderSetPerformanceMode(builder, AAudioPerformanceModeLowLatency);

            if (api.BuilderSetUsage != null)
            {
                api.BuilderSetUsage(builder, AAudioUsageGame);
            }

            if (api.BuilderSetContentType != null)
            {
                api.BuilderSetContentType(builder, AAudioContentTypeSonification);
            }

            nint stream = 0;
            if (api.BuilderOpenStream(builder, &stream) != 0)
            {
                return 0;
            }

            return stream;
        }
        finally
        {
            api.BuilderDelete(builder);
        }
    }

    private static bool WriteFrames(AAudioApi api, nint stream, void* buffer, int frameCount, int bytesPerFrame)
    {
        int framesWritten = 0;
        byte* bytePtr = (byte*)buffer;

        while (framesWritten < frameCount)
        {
            int result = api.StreamWrite(
                stream,
                bytePtr + (framesWritten * bytesPerFrame),
                frameCount - framesWritten,
                WriteTimeoutNs);

            if (result < 0)
            {
                return false;
            }

            framesWritten += result;
        }

        return true;
    }

    internal sealed class AAudioApi
    {
        public delegate* unmanaged[Cdecl]<nint*, int> CreateStreamBuilder;
        public delegate* unmanaged[Cdecl]<nint, int, void> BuilderSetDirection;
        public delegate* unmanaged[Cdecl]<nint, int, void> BuilderSetSampleRate;
        public delegate* unmanaged[Cdecl]<nint, int, void> BuilderSetChannelCount;
        public delegate* unmanaged[Cdecl]<nint, int, void> BuilderSetFormat;
        public delegate* unmanaged[Cdecl]<nint, int, void> BuilderSetSharingMode;
        public delegate* unmanaged[Cdecl]<nint, int, void> BuilderSetPerformanceMode;
        public delegate* unmanaged[Cdecl]<nint, int, void> BuilderSetUsage;
        public delegate* unmanaged[Cdecl]<nint, int, void> BuilderSetContentType;
        public delegate* unmanaged[Cdecl]<nint, nint*, int> BuilderOpenStream;
        public delegate* unmanaged[Cdecl]<nint, int> BuilderDelete;
        public delegate* unmanaged[Cdecl]<nint, int> StreamRequestStart;
        public delegate* unmanaged[Cdecl]<nint, int> StreamRequestStop;
        public delegate* unmanaged[Cdecl]<nint, int> StreamRequestPause;
        public delegate* unmanaged[Cdecl]<nint, int> StreamRequestFlush;
        public delegate* unmanaged[Cdecl]<nint, void*, int, long, int> StreamWrite;
        public delegate* unmanaged[Cdecl]<nint, int> StreamClose;

        public static AAudioApi? TryLoad()
        {
            if (!NativeLibrary.TryLoad("libaaudio.so", out nint lib))
            {
                return null;
            }

            if (!NativeLibrary.TryGetExport(lib, "AAudio_createStreamBuilder", out nint createBuilder)
                || !NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_setDirection", out nint setDirection)
                || !NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_setSampleRate", out nint setSampleRate)
                || !NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_setChannelCount", out nint setChannelCount)
                || !NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_setFormat", out nint setFormat)
                || !NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_setSharingMode", out nint setSharingMode)
                || !NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_setPerformanceMode", out nint setPerfMode)
                || !NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_openStream", out nint openStream)
                || !NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_delete", out nint deleteBuilder)
                || !NativeLibrary.TryGetExport(lib, "AAudioStream_requestStart", out nint reqStart)
                || !NativeLibrary.TryGetExport(lib, "AAudioStream_requestStop", out nint reqStop)
                || !NativeLibrary.TryGetExport(lib, "AAudioStream_requestPause", out nint reqPause)
                || !NativeLibrary.TryGetExport(lib, "AAudioStream_requestFlush", out nint reqFlush)
                || !NativeLibrary.TryGetExport(lib, "AAudioStream_write", out nint write)
                || !NativeLibrary.TryGetExport(lib, "AAudioStream_close", out nint close))
            {
                return null;
            }

            // Optional API 28+ exports
            NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_setUsage", out nint setUsage);
            NativeLibrary.TryGetExport(lib, "AAudioStreamBuilder_setContentType", out nint setContentType);

            return new AAudioApi
            {
                CreateStreamBuilder = (delegate* unmanaged[Cdecl]<nint*, int>)createBuilder,
                BuilderSetDirection = (delegate* unmanaged[Cdecl]<nint, int, void>)setDirection,
                BuilderSetSampleRate = (delegate* unmanaged[Cdecl]<nint, int, void>)setSampleRate,
                BuilderSetChannelCount = (delegate* unmanaged[Cdecl]<nint, int, void>)setChannelCount,
                BuilderSetFormat = (delegate* unmanaged[Cdecl]<nint, int, void>)setFormat,
                BuilderSetSharingMode = (delegate* unmanaged[Cdecl]<nint, int, void>)setSharingMode,
                BuilderSetPerformanceMode = (delegate* unmanaged[Cdecl]<nint, int, void>)setPerfMode,
                BuilderSetUsage = (delegate* unmanaged[Cdecl]<nint, int, void>)setUsage,
                BuilderSetContentType = (delegate* unmanaged[Cdecl]<nint, int, void>)setContentType,
                BuilderOpenStream = (delegate* unmanaged[Cdecl]<nint, nint*, int>)openStream,
                BuilderDelete = (delegate* unmanaged[Cdecl]<nint, int>)deleteBuilder,
                StreamRequestStart = (delegate* unmanaged[Cdecl]<nint, int>)reqStart,
                StreamRequestStop = (delegate* unmanaged[Cdecl]<nint, int>)reqStop,
                StreamRequestPause = (delegate* unmanaged[Cdecl]<nint, int>)reqPause,
                StreamRequestFlush = (delegate* unmanaged[Cdecl]<nint, int>)reqFlush,
                StreamWrite = (delegate* unmanaged[Cdecl]<nint, void*, int, long, int>)write,
                StreamClose = (delegate* unmanaged[Cdecl]<nint, int>)close,
            };
        }
    }
}
#endif
