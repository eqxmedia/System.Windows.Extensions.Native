using System.Media.Internals;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed unsafe class PulseAudioBackendTests
{
    private static int s_openFail;
    private static int s_writeFail;
    private static int s_openCount;
    private static int s_writeCount;
    private static int s_drainCount;
    private static int s_flushCount;
    private static int s_freeCount;
    private static int s_lastFormat;

    private static void ResetState()
    {
        s_openFail = 0;
        s_writeFail = 0;
        s_openCount = 0;
        s_writeCount = 0;
        s_drainCount = 0;
        s_flushCount = 0;
        s_freeCount = 0;
        s_lastFormat = -1;
    }

    internal static PulseAudioBackend.PulseSimpleApi CreateMockApi()
    {
        return new PulseAudioBackend.PulseSimpleApi
        {
            SimpleNew = &MockSimpleNew,
            SimpleWrite = &MockSimpleWrite,
            SimpleDrain = &MockSimpleDrain,
            SimpleFlush = &MockSimpleFlush,
            SimpleFree = &MockSimpleFree,
        };
    }

    [Fact]
    public void NullApi_ReturnsNullPlaybackAndIsUnavailable()
    {
        var backend = new PulseAudioBackend(null);
        Assert.False(backend.IsAvailable);

        WavAudioData wav = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
        Assert.Same(NullAudioPlayback.Instance, backend.Play(wav, loop: false));
        backend.PlaySync(wav);
        backend.PlaySystemSound(SystemSoundKind.Beep);
    }

    [Fact]
    public void IsAvailable_ReflectsServerReachability()
    {
        ResetState();
        var reachable = new PulseAudioBackend(CreateMockApi());
        Assert.True(reachable.IsAvailable);
        Assert.Equal(1, s_openCount);
        Assert.Equal(1, s_freeCount);

        ResetState();
        s_openFail = 1;
        var unreachable = new PulseAudioBackend(CreateMockApi());
        Assert.False(unreachable.IsAvailable);
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(1, 16)]
    [InlineData(1, 24)]
    [InlineData(1, 32)]
    [InlineData(3, 32)]
    public void PlaySync_AllSupportedWavFormats_WritesAndDrains(ushort audioFormat, ushort bitsPerSample)
    {
        ResetState();
        var backend = new PulseAudioBackend(CreateMockApi());
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(audioFormat, 2, 44100, bitsPerSample, frames: 600);

        backend.PlaySync(wav);

        Assert.Equal(1, s_openCount);
        Assert.Equal(5, s_lastFormat); // Mixer outputs Float32LE
        Assert.True(s_writeCount > 0);
        Assert.Equal(1, s_drainCount);
        Assert.Equal(1, s_freeCount);
    }

    [Fact]
    public void PlaySync_ErrorPaths_HandleGracefully()
    {
        var backend = new PulseAudioBackend(CreateMockApi());
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 400);

        // Unsupported bit depth
        ResetState();
        backend.PlaySync(AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 12, frames: 100));
        Assert.Equal(0, s_openCount);

        // Open failure
        ResetState();
        s_openFail = 1;
        backend.PlaySync(wav);
        Assert.Equal(0, s_freeCount);

        // Write failure
        ResetState();
        s_writeFail = 1;
        backend.PlaySync(wav);
        Assert.Equal(1, s_freeCount);
        Assert.Equal(0, s_drainCount);
    }

    [Fact]
    public void PlayLooping_AndStop_FlushesAndFrees()
    {
        ResetState();
        var backend = new PulseAudioBackend(CreateMockApi());
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 1024);

        using IAudioPlayback playback = backend.Play(wav, loop: true);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_writeCount) >= 2, TimeSpan.FromSeconds(2));
        playback.Stop();
        playback.Dispose();
        playback.Dispose();

        SpinWait.SpinUntil(() => Volatile.Read(ref s_freeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.True(Volatile.Read(ref s_flushCount) >= 1 || Volatile.Read(ref s_freeCount) >= 1);
    }

    [Fact]
    public void PlaySystemSound_TriggersPlayback()
    {
        ResetState();
        var backend = new PulseAudioBackend(CreateMockApi());
        backend.PlaySystemSound(SystemSoundKind.Hand);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_freeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.True(Volatile.Read(ref s_openCount) >= 1);
    }

    [Fact]
    public void ConcurrentPlayCalls_ShareSinglePulseStream()
    {
        ResetState();
        var backend = new PulseAudioBackend(CreateMockApi());
        WavAudioData loopWav = AlsaAudioBackendTests.CreateTestWav(1, 2, 44100, 16, frames: 2048);
        WavAudioData sfxWav = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 600);

        using IAudioPlayback music = backend.Play(loopWav, loop: true);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_writeCount) >= 1, TimeSpan.FromSeconds(2));

        using IAudioPlayback sfx1 = backend.Play(sfxWav, loop: false);
        using IAudioPlayback sfx2 = backend.Play(sfxWav, loop: false);
        backend.PlaySystemSound(SystemSoundKind.Beep);
        backend.PlaySync(sfxWav);

        Assert.Equal(1, Volatile.Read(ref s_openCount));

        music.Stop();
        SpinWait.SpinUntil(() => Volatile.Read(ref s_freeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref s_openCount));
        Assert.Equal(1, Volatile.Read(ref s_freeCount));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint MockSimpleNew(
        nint server,
        nint name,
        int dir,
        nint dev,
        nint streamName,
        PulseAudioBackend.PaSampleSpec* ss,
        nint map,
        PulseAudioBackend.PaBufferAttr* attr,
        int* error)
    {
        Interlocked.Increment(ref s_openCount);
        s_lastFormat = ss->Format;
        if (s_openFail != 0)
        {
            *error = -1;
            return 0;
        }

        return (nint)0x2345;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockSimpleWrite(nint handle, void* data, nuint bytes, int* error)
    {
        if (s_writeFail != 0)
        {
            *error = -1;
            return -1;
        }

        Interlocked.Increment(ref s_writeCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockSimpleDrain(nint handle, int* error)
    {
        Interlocked.Increment(ref s_drainCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockSimpleFlush(nint handle, int* error)
    {
        Interlocked.Increment(ref s_flushCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void MockSimpleFree(nint handle)
    {
        Interlocked.Increment(ref s_freeCount);
    }
}
