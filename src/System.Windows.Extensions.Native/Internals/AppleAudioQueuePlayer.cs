#if !BROWSER
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace System.Media.Internals;

[SuppressMessage("Security", "S6640:Make sure that using \"unsafe\" is safe here.", Justification = "Direct native C-ABI audio interop requires unmanaged pointers for zero-reflection NativeAOT compatibility.")]
internal sealed unsafe class AppleAudioQueuePlayer
{
    private const string AudioToolboxLib = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const uint KAudioFormatLinearPcm = 0x6C70636D; // 'lpcm'
    private const uint KAudioFormatFlagIsFloat = 1u << 0;
    private const uint KAudioFormatFlagIsPacked = 1u << 3;
    private const int BufferCount = 3;

    private static readonly AudioQueueApi? s_defaultApi = AudioQueueApi.TryLoad();

    private readonly AudioQueueApi? _api;
    private readonly AudioMixer _mixer = new();
#if NET9_0_OR_GREATER
    private readonly Lock _queueLock = new();
#else
    private readonly object _queueLock = new();
#endif
    private readonly AudioQueueOutputCallback _callbackDelegate;
    private readonly float[] _mixBuffer = new float[AudioMixer.ChunkSamples];
    private nint _queue;
    private int _activeBuffers;

    public AppleAudioQueuePlayer()
        : this(s_defaultApi)
    {
    }

    internal AppleAudioQueuePlayer(AudioQueueApi? api)
    {
        _api = api;
        _callbackDelegate = OnBufferComplete;
    }

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        if (_api is null || !AudioMixerVoice.IsSupportedWav(wav))
        {
            return NullAudioPlayback.Instance;
        }

        var voice = new AudioMixerVoice(wav, loop);
        if (!EnqueueVoice(voice))
        {
            return NullAudioPlayback.Instance;
        }

        return voice;
    }

    public void PlaySync(WavAudioData wav)
    {
        if (_api is null || !AudioMixerVoice.IsSupportedWav(wav))
        {
            return;
        }

        using var voice = new AudioMixerVoice(wav, loop: false);
        if (EnqueueVoice(voice))
        {
            voice.Wait();
        }
    }

    public static void PlaySystemSound(uint systemSoundId)
    {
        if (s_defaultApi is not null && s_defaultApi.PlaySystemSoundNative != null)
        {
            s_defaultApi.PlaySystemSoundNative(systemSoundId);
        }
    }

    internal void InvokeBufferCompleteForTesting(nint queue, AudioQueueBuffer* buffer)
    {
        OnBufferComplete(0, queue, buffer);
    }

    private bool EnqueueVoice(AudioMixerVoice voice)
    {
        lock (_queueLock)
        {
            bool shouldStart = _mixer.Enqueue(voice);
            if (!shouldStart || _queue != 0)
            {
                return true;
            }

            return StartQueueLocked();
        }
    }

    private bool StartQueueLocked()
    {
        if (_api is null)
        {
            _mixer.FailAllVoices();
            return false;
        }

        const uint BytesPerFrame = AudioMixer.Channels * sizeof(float);

        var desc = new AudioStreamBasicDescription
        {
            SampleRate = AudioMixer.SampleRate,
            FormatId = KAudioFormatLinearPcm,
            FormatFlags = KAudioFormatFlagIsPacked | KAudioFormatFlagIsFloat,
            BytesPerPacket = BytesPerFrame,
            FramesPerPacket = 1,
            BytesPerFrame = BytesPerFrame,
            ChannelsPerFrame = AudioMixer.Channels,
            BitsPerChannel = 32,
        };

        nint callbackPtr = Marshal.GetFunctionPointerForDelegate(_callbackDelegate);
        nint queue = 0;
        int status = _api.NewOutput(&desc, callbackPtr, 0, 0, 0, 0, &queue);
        if (status != 0 || queue == 0)
        {
            _mixer.FailAllVoices();
            return false;
        }

        uint chunkBytes = (uint)(AudioMixer.ChunkSamples * sizeof(float));
        int enqueued = 0;

        for (int i = 0; i < BufferCount; i++)
        {
            AudioQueueBuffer* buffer = null;
            if (_api.AllocateBuffer(queue, chunkBytes, &buffer) != 0 || buffer == null)
            {
                break;
            }

            if (FillAndEnqueueLocked(queue, buffer, out _))
            {
                enqueued++;
            }
            else
            {
                _api.FreeBuffer(queue, buffer);
                break;
            }
        }

        if (enqueued == 0)
        {
            _api.Dispose(queue, 1);
            _mixer.FailAllVoices();
            return false;
        }

        _queue = queue;
        _activeBuffers = enqueued;

        if (_api.Start(queue, 0) != 0)
        {
            _queue = 0;
            _activeBuffers = 0;
            _api.Stop(queue, 1);
            _api.Dispose(queue, 1);
            _mixer.FailAllVoices();
            return false;
        }

        return true;
    }

    private void OnBufferComplete(nint userData, nint queue, AudioQueueBuffer* buffer)
    {
        nint queueToDispose = 0;

        lock (_queueLock)
        {
            if (queue == 0 || buffer == null || _queue != queue)
            {
                return;
            }

            if (FillAndEnqueueLocked(queue, buffer, out bool stoppedInChunk))
            {
                return;
            }

            _activeBuffers--;

            if (_activeBuffers <= 0 || stoppedInChunk)
            {
                queueToDispose = _queue;
                _queue = 0;
                _activeBuffers = 0;
                _mixer.CompleteDeferred();
            }
        }

        if (queueToDispose != 0 && _api is not null)
        {
            ThreadPool.UnsafeQueueUserWorkItem(
                static state =>
                {
                    state.Api.Stop(state.Queue, 1);
                    state.Api.Dispose(state.Queue, 1);
                },
                (Api: _api, Queue: queueToDispose),
                preferLocal: false);
        }
    }

    private bool FillAndEnqueueLocked(nint queue, AudioQueueBuffer* buffer, out bool stoppedInChunk)
    {
        stoppedInChunk = false;
        if (_api is null)
        {
            return false;
        }

        int maxFrames = (int)(buffer->AudioDataBytesCapacity / (AudioMixer.Channels * sizeof(float)));
        int outputFrames = Math.Min(AudioMixer.ChunkFrames, maxFrames);
        if (outputFrames <= 0)
        {
            return false;
        }

        Span<float> mixSpan = _mixBuffer.AsSpan(0, outputFrames * AudioMixer.Channels);
        if (!_mixer.MixNextChunk(mixSpan, outputFrames, out stoppedInChunk))
        {
            return false;
        }

        int byteSize = mixSpan.Length * sizeof(float);
        fixed (float* srcPtr = mixSpan)
        {
            Buffer.MemoryCopy(srcPtr, (void*)buffer->AudioData, buffer->AudioDataBytesCapacity, byteSize);
        }

        buffer->AudioDataByteSize = (uint)byteSize;
        if (_api.EnqueueBuffer(queue, buffer, 0, 0) != 0)
        {
            return false;
        }

        _mixer.FinishChunk();
        return true;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AudioQueueOutputCallback(nint userData, nint queue, AudioQueueBuffer* buffer);

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioStreamBasicDescription
    {
        public double SampleRate;
        public uint FormatId;
        public uint FormatFlags;
        public uint BytesPerPacket;
        public uint FramesPerPacket;
        public uint BytesPerFrame;
        public uint ChannelsPerFrame;
        public uint BitsPerChannel;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioQueueBuffer
    {
        public uint AudioDataBytesCapacity;
        public nint AudioData;
        public uint AudioDataByteSize;
        public nint UserData;
        public uint PacketDescriptionCapacity;
        public nint PacketDescriptions;
        public uint PacketDescriptionCount;
    }

    internal sealed class AudioQueueApi
    {
        public delegate* unmanaged[Cdecl]<AudioStreamBasicDescription*, nint, nint, nint, nint, uint, nint*, int> NewOutput;
        public delegate* unmanaged[Cdecl]<nint, uint, AudioQueueBuffer**, int> AllocateBuffer;
        public delegate* unmanaged[Cdecl]<nint, AudioQueueBuffer*, uint, nint, int> EnqueueBuffer;
        public delegate* unmanaged[Cdecl]<nint, AudioQueueBuffer*, int> FreeBuffer;
        public delegate* unmanaged[Cdecl]<nint, nint, int> Start;
        public delegate* unmanaged[Cdecl]<nint, byte, int> Stop;
        public delegate* unmanaged[Cdecl]<nint, byte, int> Dispose;
        public delegate* unmanaged[Cdecl]<uint, void> PlaySystemSoundNative;

        public static AudioQueueApi? TryLoad()
        {
            if (!NativeLibrary.TryLoad(AudioToolboxLib, out nint lib))
            {
                return null;
            }

            if (!NativeLibrary.TryGetExport(lib, "AudioQueueNewOutput", out nint newOutput)
                || !NativeLibrary.TryGetExport(lib, "AudioQueueAllocateBuffer", out nint allocBuf)
                || !NativeLibrary.TryGetExport(lib, "AudioQueueEnqueueBuffer", out nint enqBuf)
                || !NativeLibrary.TryGetExport(lib, "AudioQueueFreeBuffer", out nint freeBuf)
                || !NativeLibrary.TryGetExport(lib, "AudioQueueStart", out nint start)
                || !NativeLibrary.TryGetExport(lib, "AudioQueueStop", out nint stop)
                || !NativeLibrary.TryGetExport(lib, "AudioQueueDispose", out nint dispose))
            {
                return null;
            }

            NativeLibrary.TryGetExport(lib, "AudioServicesPlaySystemSound", out nint playSysSound);

            return new AudioQueueApi
            {
                NewOutput = (delegate* unmanaged[Cdecl]<AudioStreamBasicDescription*, nint, nint, nint, nint, uint, nint*, int>)newOutput,
                AllocateBuffer = (delegate* unmanaged[Cdecl]<nint, uint, AudioQueueBuffer**, int>)allocBuf,
                EnqueueBuffer = (delegate* unmanaged[Cdecl]<nint, AudioQueueBuffer*, uint, nint, int>)enqBuf,
                FreeBuffer = (delegate* unmanaged[Cdecl]<nint, AudioQueueBuffer*, int>)freeBuf,
                Start = (delegate* unmanaged[Cdecl]<nint, nint, int>)start,
                Stop = (delegate* unmanaged[Cdecl]<nint, byte, int>)stop,
                Dispose = (delegate* unmanaged[Cdecl]<nint, byte, int>)dispose,
                PlaySystemSoundNative = (delegate* unmanaged[Cdecl]<uint, void>)playSysSound,
            };
        }
    }
}
#endif
