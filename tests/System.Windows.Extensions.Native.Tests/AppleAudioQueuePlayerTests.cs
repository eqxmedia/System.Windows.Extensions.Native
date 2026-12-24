using System.Media.Internals;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed unsafe class AppleAudioQueuePlayerTests
{
    private static int s_newOutputFail;
    private static int s_allocFail;
    private static int s_enqueueFail;
    private static int s_startFail;
    private static int s_newOutputCount;
    private static int s_enqueueCount;
    private static int s_freeCount;
    private static int s_stopCount;
    private static int s_disposeCount;
    private static uint s_lastFormatFlags;
    private static AppleAudioQueuePlayer.AudioQueueBuffer* s_lastAllocatedBuffer;

    private static void ResetState()
    {
        s_newOutputFail = 0;
        s_allocFail = 0;
        s_enqueueFail = 0;
        s_startFail = 0;
        s_newOutputCount = 0;
        s_enqueueCount = 0;
        s_freeCount = 0;
        s_stopCount = 0;
        s_disposeCount = 0;
        s_lastFormatFlags = 0;
        s_lastAllocatedBuffer = null;
    }

    private static AppleAudioQueuePlayer.AudioQueueApi CreateMockApi()
    {
        return new AppleAudioQueuePlayer.AudioQueueApi
        {
            NewOutput = &MockNewOutput,
            AllocateBuffer = &MockAllocateBuffer,
            EnqueueBuffer = &MockEnqueueBuffer,
            FreeBuffer = &MockFreeBuffer,
            Start = &MockStart,
            Stop = &MockStop,
            Dispose = &MockDispose,
            PlaySystemSoundNative = null,
        };
    }

    [Fact]
    public void NullApi_AndEmptyData_FailGracefully()
    {
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 64);
        var nullApiPlayer = new AppleAudioQueuePlayer(api: null);
        Assert.Same(NullAudioPlayback.Instance, nullApiPlayer.Play(wav, loop: false));
        nullApiPlayer.PlaySync(wav);

        WavAudioData empty = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 0);
        var player = new AppleAudioQueuePlayer(api: CreateMockApi());
        Assert.Same(NullAudioPlayback.Instance, player.Play(empty, loop: false));
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(1, 16)]
    [InlineData(1, 24)]
    [InlineData(1, 32)]
    [InlineData(3, 32)]
    public void PlayAndBufferCallbacks_MixesAsFloatAndCompletesNormally(ushort audioFormat, ushort bitsPerSample)
    {
        ResetState();
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(audioFormat, 2, 44100, bitsPerSample, frames: 200);
        var player = new AppleAudioQueuePlayer(api: CreateMockApi());

        using IAudioPlayback playback = player.Play(wav, loop: false);
        Assert.NotSame(NullAudioPlayback.Instance, playback);
        Assert.Equal(1, s_newOutputCount);
        Assert.Equal(9u, s_lastFormatFlags); // Packed | Float
        Assert.Equal(1, s_enqueueCount);

        // Simulate CoreAudio returning the buffer -> drains and disposes queue
        player.InvokeBufferCompleteForTesting((nint)0x5678, s_lastAllocatedBuffer);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_disposeCount) >= 1, TimeSpan.FromSeconds(2));

        playback.Stop();
        playback.Dispose();
        playback.Dispose(); // idempotent
        Assert.Equal(1, Volatile.Read(ref s_stopCount));
        Assert.Equal(1, Volatile.Read(ref s_disposeCount));
    }

    [Fact]
    public void LoopingMode_RefillsBufferOnCallbackUntilStopped()
    {
        ResetState();
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 200);
        var player = new AppleAudioQueuePlayer(api: CreateMockApi());

        using IAudioPlayback playback = player.Play(wav, loop: true);
        int before = s_enqueueCount;
        player.InvokeBufferCompleteForTesting((nint)0x5678, s_lastAllocatedBuffer);
        Assert.Equal(before + 1, s_enqueueCount);

        playback.Stop();
        player.InvokeBufferCompleteForTesting((nint)0x5678, s_lastAllocatedBuffer);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_disposeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref s_disposeCount));
    }

    [Fact]
    public void ConcurrentPlayCalls_ShareSingleAudioQueue()
    {
        ResetState();
        WavAudioData loopWav = AlsaAudioBackendTests.CreateTestWav(1, 2, 44100, 16, frames: 2048);
        WavAudioData sfxWav = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 200);
        var player = new AppleAudioQueuePlayer(api: CreateMockApi());

        using IAudioPlayback music = player.Play(loopWav, loop: true);
        using IAudioPlayback sfx1 = player.Play(sfxWav, loop: false);
        using IAudioPlayback sfx2 = player.Play(sfxWav, loop: false);

        Assert.Equal(1, s_newOutputCount);

        // Drive a callback to mix all active voices together
        int before = s_enqueueCount;
        player.InvokeBufferCompleteForTesting((nint)0x5678, s_lastAllocatedBuffer);
        Assert.Equal(before + 1, s_enqueueCount);
        Assert.Equal(1, s_newOutputCount);

        music.Stop();
        player.InvokeBufferCompleteForTesting((nint)0x5678, s_lastAllocatedBuffer);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_disposeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref s_newOutputCount));
        Assert.Equal(1, Volatile.Read(ref s_disposeCount));
    }

    [Fact]
    public void Play_ErrorPaths_CleanUpResources()
    {
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 200);

        // NewOutput failure
        ResetState();
        s_newOutputFail = 1;
        var p1 = new AppleAudioQueuePlayer(api: CreateMockApi());
        Assert.Same(NullAudioPlayback.Instance, p1.Play(wav, loop: false));

        // AllocateBuffer failure
        ResetState();
        s_allocFail = 1;
        var p2 = new AppleAudioQueuePlayer(api: CreateMockApi());
        Assert.Same(NullAudioPlayback.Instance, p2.Play(wav, loop: false));
        Assert.Equal(1, s_disposeCount);

        // EnqueueBuffer failure
        ResetState();
        s_enqueueFail = 1;
        var p3 = new AppleAudioQueuePlayer(api: CreateMockApi());
        Assert.Same(NullAudioPlayback.Instance, p3.Play(wav, loop: false));
        Assert.True(s_freeCount >= 1);
        Assert.Equal(1, s_disposeCount);

        // Start failure
        ResetState();
        s_startFail = 1;
        var p4 = new AppleAudioQueuePlayer(api: CreateMockApi());
        Assert.Same(NullAudioPlayback.Instance, p4.Play(wav, loop: false));
        Assert.Equal(1, s_disposeCount);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockNewOutput(
        AppleAudioQueuePlayer.AudioStreamBasicDescription* format,
        nint callback,
        nint userData,
        nint runLoop,
        nint runLoopMode,
        uint flags,
        nint* queue)
    {
        Interlocked.Increment(ref s_newOutputCount);
        s_lastFormatFlags = format->FormatFlags;
        if (s_newOutputFail != 0)
        {
            *queue = 0;
            return -1;
        }

        *queue = (nint)0x5678;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockAllocateBuffer(nint queue, uint capacity, AppleAudioQueuePlayer.AudioQueueBuffer** buffer)
    {
        if (s_allocFail != 0)
        {
            *buffer = null;
            return -1;
        }

        AppleAudioQueuePlayer.AudioQueueBuffer* buf = (AppleAudioQueuePlayer.AudioQueueBuffer*)NativeMemory.AllocZeroed((nuint)sizeof(AppleAudioQueuePlayer.AudioQueueBuffer));
        buf->AudioDataBytesCapacity = capacity;
        buf->AudioData = (nint)NativeMemory.AllocZeroed(capacity);
        *buffer = buf;
        s_lastAllocatedBuffer = buf;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockEnqueueBuffer(nint queue, AppleAudioQueuePlayer.AudioQueueBuffer* buffer, uint numDescs, nint descs)
    {
        if (s_enqueueFail != 0)
        {
            return -1;
        }

        Interlocked.Increment(ref s_enqueueCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockFreeBuffer(nint queue, AppleAudioQueuePlayer.AudioQueueBuffer* buffer)
    {
        Interlocked.Increment(ref s_freeCount);
        if (buffer != null)
        {
            if (buffer->AudioData != 0)
            {
                NativeMemory.Free((void*)buffer->AudioData);
            }

            NativeMemory.Free(buffer);
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockStart(nint queue, nint startTime) => s_startFail != 0 ? -1 : 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockStop(nint queue, byte immediate)
    {
        Interlocked.Increment(ref s_stopCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockDispose(nint queue, byte immediate)
    {
        Interlocked.Increment(ref s_disposeCount);
        return 0;
    }
}
