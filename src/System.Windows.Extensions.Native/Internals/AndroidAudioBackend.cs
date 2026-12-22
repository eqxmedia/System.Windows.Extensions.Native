#if !BROWSER
using System.Runtime.InteropServices;

namespace System.Media.Internals;

internal sealed unsafe class AndroidAudioBackend : IAudioBackend
{
    private const int AAudioDirectionOutput = 0;
    private const int AAudioFormatPcmI16 = 1;
    private const int AAudioFormatPcmFloat = 2;
    private const int AAudioSharingModeShared = 1;
    private const int AAudioPerformanceModeNone = 10;
    private const int AAudioPerformanceModeLowLatency = 12;
    private const int AAudioUsageGame = 14;
    private const int AAudioContentTypeMusic = 2;
    private const int AAudioContentTypeSonification = 4;
    private const long WriteTimeoutNs = 100_000_000; // 100 ms

    private static readonly AAudioApi? s_api = AAudioApi.TryLoad();
    private static readonly AudioWorkerPool s_workerPool = new();

    private readonly AAudioApi? _api;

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
        if (_api is null || wav.DataLength <= 0)
        {
            return NullAudioPlayback.Instance;
        }

        var playback = new AndroidStreamPlayback(_api, wav, loop);
        s_workerPool.Enqueue(playback);
        return playback;
    }

    public void PlaySync(WavAudioData wav)
    {
        if (_api is null || wav.DataLength <= 0)
        {
            return;
        }

        using var playback = new AndroidStreamPlayback(_api, wav, loop: false);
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

    private static int ResolveAAudioFormat(WavAudioData wav, out bool convertToPcm16)
    {
        if (wav.IsIeeeFloat && wav.BitsPerSample == 32)
        {
            convertToPcm16 = false;
            return AAudioFormatPcmFloat;
        }

        if (wav.BitsPerSample == 16)
        {
            convertToPcm16 = false;
            return AAudioFormatPcmI16;
        }

        if (wav.BitsPerSample is 8 or 24 or 32)
        {
            convertToPcm16 = true;
            return AAudioFormatPcmI16;
        }

        convertToPcm16 = false;
        return -1;
    }

    private sealed class AudioWorkerPool
    {
        private const int MaxWorkers = 8;
        private const int IdleTimeoutMs = 30_000;

        private readonly object _sync = new();
        private readonly Queue<AndroidStreamPlayback> _queue = new();
        private int _workerCount;
        private int _idleWorkers;
        private ulong _workerSeq;

        public void Enqueue(AndroidStreamPlayback playback)
        {
            bool spawnWorker = false;
            ulong workerId = 0;

            lock (_sync)
            {
                _queue.Enqueue(playback);
                if (_idleWorkers > 0)
                {
                    Monitor.Pulse(_sync);
                }
                else if (_workerCount < MaxWorkers)
                {
                    _workerCount++;
                    workerId = unchecked(++_workerSeq);
                    spawnWorker = true;
                }
            }

            if (spawnWorker)
            {
                var thread = new Thread(WorkerLoop)
                {
                    Name = $"EQXMedia.System.Windows.Extensions.Native.AudioWorker#{workerId}",
                    IsBackground = true,
                };
                thread.Start();
            }
        }

        private void WorkerLoop()
        {
            while (true)
            {
                AndroidStreamPlayback item;
                lock (_sync)
                {
                    while (_queue.Count == 0)
                    {
                        _idleWorkers++;
                        bool pulsed = Monitor.Wait(_sync, IdleTimeoutMs);
                        _idleWorkers--;

                        if (!pulsed && _queue.Count == 0)
                        {
                            _workerCount--;
                            return;
                        }
                    }

                    item = _queue.Dequeue();
                }

                try
                {
                    item.RunBlocking();
                }
                catch
                {
                    // Never allow worker exceptions to terminate the audio pool thread.
                }
            }
        }
    }

    private sealed class AndroidStreamPlayback(AAudioApi api, WavAudioData wav, bool loop) : IAudioPlayback
    {
        private readonly object _sync = new();
        private nint _stream;
        private volatile bool _stopped;
        private int _disposed;

        public void RunBlocking()
        {
            if (_stopped || wav.DataLength <= 0 || wav.Channels <= 0 || wav.BlockAlign <= 0)
            {
                return;
            }

            int format = ResolveAAudioFormat(wav, out bool convertToPcm16);
            if (format < 0)
            {
                return;
            }

            nint stream = OpenStream(format, isMusic: loop);
            if (stream == 0)
            {
                return;
            }

            lock (_sync)
            {
                if (_stopped)
                {
                    api.StreamClose(stream);
                    return;
                }

                _stream = stream;
            }

            try
            {
                if (api.StreamRequestStart(stream) != 0)
                {
                    return;
                }

                int bytesPerFrame = wav.BlockAlign;
                int totalFrames = wav.DataLength / bytesPerFrame;
                int chunkFrames = Math.Max(256, wav.SampleRate / 50); // ~20ms chunks for responsive Stop()
                short[]? pcm16Buffer = convertToPcm16 ? new short[chunkFrames * wav.Channels] : null;

                fixed (byte* basePtr = wav.RawWavBytes)
                {
                    byte* dataStart = basePtr + wav.DataOffset;
                    do
                    {
                        int frameOffset = 0;
                        while (!_stopped && frameOffset < totalFrames)
                        {
                            int framesToWrite = Math.Min(chunkFrames, totalFrames - frameOffset);
                            if (convertToPcm16 && pcm16Buffer is not null)
                            {
                                ConvertChunkToPcm16(
                                    dataStart + (frameOffset * bytesPerFrame),
                                    wav.BitsPerSample,
                                    framesToWrite * wav.Channels,
                                    pcm16Buffer);

                                fixed (short* pcmPtr = pcm16Buffer)
                                {
                                    if (!WriteFrames(stream, pcmPtr, framesToWrite, wav.Channels * sizeof(short)))
                                    {
                                        return;
                                    }
                                }
                            }
                            else
                            {
                                if (!WriteFrames(stream, dataStart + (frameOffset * bytesPerFrame), framesToWrite, bytesPerFrame))
                                {
                                    return;
                                }
                            }

                            frameOffset += framesToWrite;
                        }
                    }
                    while (loop && !_stopped);
                }

                if (!_stopped)
                {
                    api.StreamRequestStop(stream);
                }
            }
            finally
            {
                lock (_sync)
                {
                    _stream = 0;
                }

                api.StreamClose(stream);
            }
        }

        public void Stop()
        {
            _stopped = true;
            lock (_sync)
            {
                if (_stream != 0)
                {
                    api.StreamRequestPause(_stream);
                    api.StreamRequestFlush(_stream);
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Stop();
        }

        private nint OpenStream(int format, bool isMusic)
        {
            nint builder = 0;
            if (api.CreateStreamBuilder(&builder) != 0 || builder == 0)
            {
                return 0;
            }

            try
            {
                api.BuilderSetDirection(builder, AAudioDirectionOutput);
                api.BuilderSetSampleRate(builder, wav.SampleRate);
                api.BuilderSetChannelCount(builder, wav.Channels);
                api.BuilderSetFormat(builder, format);
                api.BuilderSetSharingMode(builder, AAudioSharingModeShared);
                api.BuilderSetPerformanceMode(builder, isMusic ? AAudioPerformanceModeNone : AAudioPerformanceModeLowLatency);

                if (api.BuilderSetUsage != null)
                {
                    api.BuilderSetUsage(builder, AAudioUsageGame);
                }

                if (api.BuilderSetContentType != null)
                {
                    api.BuilderSetContentType(builder, isMusic ? AAudioContentTypeMusic : AAudioContentTypeSonification);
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

        private bool WriteFrames(nint stream, void* buffer, int frameCount, int bytesPerFrame)
        {
            int framesWritten = 0;
            byte* bytePtr = (byte*)buffer;

            while (!_stopped && framesWritten < frameCount)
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

        private static void ConvertChunkToPcm16(byte* src, ushort bitsPerSample, int sampleCount, short[] dst)
        {
            switch (bitsPerSample)
            {
                case 8:
                    for (int i = 0; i < sampleCount; i++)
                    {
                        dst[i] = (short)((src[i] - 128) << 8);
                    }
                    break;
                case 24:
                    for (int i = 0; i < sampleCount; i++)
                    {
                        int offset = i * 3;
                        dst[i] = (short)(src[offset + 1] | (src[offset + 2] << 8));
                    }
                    break;
                case 32:
                    int* intSrc = (int*)src;
                    for (int i = 0; i < sampleCount; i++)
                    {
                        dst[i] = (short)(intSrc[i] >> 16);
                    }
                    break;
            }
        }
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
