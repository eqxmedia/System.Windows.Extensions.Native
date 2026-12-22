#if !BROWSER
using System.Runtime.InteropServices;

namespace System.Media.Internals;

internal sealed unsafe class AppleAudioQueuePlayer : IAudioPlayback
{
    private const string AudioToolboxLib = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const uint KAudioFormatLinearPcm = 0x6C70636D; // 'lpcm'
    private const uint KAudioFormatFlagIsFloat = 1u << 0;
    private const uint KAudioFormatFlagIsSignedInteger = 1u << 2;
    private const uint KAudioFormatFlagIsPacked = 1u << 3;
    private const int BufferCount = 3;
    private const int ChunkBytes = 16384;

    private static readonly AudioQueueApi? s_defaultApi = AudioQueueApi.TryLoad();

    private readonly AudioQueueApi? _api;
    private readonly WavAudioData _wav;
    private readonly bool _loop;
    private readonly ManualResetEventSlim _completedEvent = new(false);
    private readonly object _sync = new();
    private readonly AudioQueueOutputCallback _callbackDelegate;
    private nint _queue;
    private int _offset;
    private int _activeBuffers;
    private volatile bool _stopped;
    private int _disposed;

    public AppleAudioQueuePlayer(WavAudioData wav, bool loop)
        : this(wav, loop, s_defaultApi)
    {
    }

    internal AppleAudioQueuePlayer(WavAudioData wav, bool loop, AudioQueueApi? api)
    {
        _wav = wav;
        _loop = loop;
        _api = api;
        _callbackDelegate = OnBufferComplete;
    }

    public bool Start()
    {
        if (_api is null || _stopped || _wav.DataLength <= 0)
        {
            SignalCompleted();
            return false;
        }

        uint flags = KAudioFormatFlagIsPacked;
        if (_wav.IsIeeeFloat)
        {
            flags |= KAudioFormatFlagIsFloat;
        }
        else if (_wav.BitsPerSample > 8)
        {
            flags |= KAudioFormatFlagIsSignedInteger;
        }

        var desc = new AudioStreamBasicDescription
        {
            SampleRate = _wav.SampleRate,
            FormatId = KAudioFormatLinearPcm,
            FormatFlags = flags,
            BytesPerPacket = _wav.BlockAlign,
            FramesPerPacket = 1,
            BytesPerFrame = _wav.BlockAlign,
            ChannelsPerFrame = _wav.Channels,
            BitsPerChannel = _wav.BitsPerSample,
        };

        nint callbackPtr = Marshal.GetFunctionPointerForDelegate(_callbackDelegate);
        nint queue = 0;
        int status = _api.NewOutput(&desc, callbackPtr, 0, 0, 0, 0, &queue);
        if (status != 0 || queue == 0)
        {
            SignalCompleted();
            return false;
        }

        lock (_sync)
        {
            if (_stopped)
            {
                _api.Dispose(queue, 1);
                SignalCompletedLocked();
                return false;
            }

            _queue = queue;
        }

        int alignedChunk = Math.Max(_wav.BlockAlign, (ChunkBytes / _wav.BlockAlign) * _wav.BlockAlign);
        int enqueued = 0;

        for (int i = 0; i < BufferCount; i++)
        {
            AudioQueueBuffer* buffer = null;
            if (_api.AllocateBuffer(queue, (uint)alignedChunk, &buffer) != 0 || buffer == null)
            {
                break;
            }

            if (FillAndEnqueue(queue, buffer))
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
            Stop();
            return false;
        }

        Interlocked.Exchange(ref _activeBuffers, enqueued);
        if (_api.Start(queue, 0) != 0)
        {
            Stop();
            return false;
        }

        return true;
    }

    public void WaitForCompletion()
    {
        _completedEvent.Wait();
    }

    public void Stop()
    {
        _stopped = true;
        nint queue;
        lock (_sync)
        {
            queue = _queue;
            _queue = 0;
        }

        if (queue != 0 && _api is not null)
        {
            _api.Stop(queue, 1);
            _api.Dispose(queue, 1);
        }

        SignalCompleted();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Stop();
        lock (_sync)
        {
            _completedEvent.Dispose();
        }
    }

    public static void PlaySystemSound(uint systemSoundId)
    {
        if (s_defaultApi is not null && s_defaultApi.PlaySystemSound != null)
        {
            s_defaultApi.PlaySystemSound(systemSoundId);
        }
    }

    internal void InvokeBufferCompleteForTesting(nint queue, AudioQueueBuffer* buffer)
    {
        OnBufferComplete(0, queue, buffer);
    }

    private void SignalCompleted()
    {
        lock (_sync)
        {
            SignalCompletedLocked();
        }
    }

    private void SignalCompletedLocked()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _completedEvent.Set();
        }
    }

    private void OnBufferComplete(nint userData, nint queue, AudioQueueBuffer* buffer)
    {
        if (_stopped || queue == 0 || buffer == null)
        {
            SignalCompleted();
            return;
        }

        if (FillAndEnqueue(queue, buffer))
        {
            return;
        }

        if (Interlocked.Decrement(ref _activeBuffers) <= 0)
        {
            SignalCompleted();
        }
    }

    private bool FillAndEnqueue(nint queue, AudioQueueBuffer* buffer)
    {
        if (_api is null)
        {
            return false;
        }

        int copyOffset;
        int toCopy;

        lock (_sync)
        {
            if (_stopped || _queue != queue)
            {
                return false;
            }

            if (_offset >= _wav.DataLength)
            {
                if (!_loop)
                {
                    return false;
                }

                _offset = 0;
            }

            int remaining = _wav.DataLength - _offset;
            toCopy = Math.Min((int)buffer->AudioDataBytesCapacity, remaining);
            toCopy = (toCopy / _wav.BlockAlign) * _wav.BlockAlign;
            if (toCopy <= 0)
            {
                return false;
            }

            copyOffset = _offset;
            _offset += toCopy;
        }

        fixed (byte* srcPtr = _wav.RawWavBytes)
        {
            Buffer.MemoryCopy(srcPtr + _wav.DataOffset + copyOffset, (void*)buffer->AudioData, buffer->AudioDataBytesCapacity, toCopy);
        }

        buffer->AudioDataByteSize = (uint)toCopy;
        return _api.EnqueueBuffer(queue, buffer, 0, 0) == 0;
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
        public delegate* unmanaged[Cdecl]<uint, void> PlaySystemSound;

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
                PlaySystemSound = (delegate* unmanaged[Cdecl]<uint, void>)playSysSound,
            };
        }
    }
}
#endif
