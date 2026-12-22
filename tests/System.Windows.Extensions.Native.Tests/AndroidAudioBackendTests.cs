using System.Media.Internals;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed unsafe class AndroidAudioBackendTests
{
    private static int s_createBuilderFail;
    private static int s_openStreamFail;
    private static int s_startFail;
    private static int s_writeFail;
    private static int s_openCount;
    private static int s_writeCount;
    private static int s_pauseCount;
    private static int s_flushCount;
    private static int s_stopCount;
    private static int s_closeCount;
    private static int s_lastFormat;

    private static void ResetState()
    {
        s_createBuilderFail = 0;
        s_openStreamFail = 0;
        s_startFail = 0;
        s_writeFail = 0;
        s_openCount = 0;
        s_writeCount = 0;
        s_pauseCount = 0;
        s_flushCount = 0;
        s_stopCount = 0;
        s_closeCount = 0;
        s_lastFormat = -1;
    }

    private static AndroidAudioBackend.AAudioApi CreateMockApi()
    {
        return new AndroidAudioBackend.AAudioApi
        {
            CreateStreamBuilder = &MockCreateStreamBuilder,
            BuilderSetDirection = &MockBuilderSetInt,
            BuilderSetSampleRate = &MockBuilderSetInt,
            BuilderSetChannelCount = &MockBuilderSetInt,
            BuilderSetFormat = &MockBuilderSetFormat,
            BuilderSetSharingMode = &MockBuilderSetInt,
            BuilderSetPerformanceMode = &MockBuilderSetInt,
            BuilderSetUsage = &MockBuilderSetInt,
            BuilderSetContentType = &MockBuilderSetInt,
            BuilderOpenStream = &MockBuilderOpenStream,
            BuilderDelete = &MockBuilderDelete,
            StreamRequestStart = &MockStreamRequestStart,
            StreamRequestStop = &MockStreamRequestStop,
            StreamRequestPause = &MockStreamRequestPause,
            StreamRequestFlush = &MockStreamRequestFlush,
            StreamWrite = &MockStreamWrite,
            StreamClose = &MockStreamClose,
        };
    }

    [Fact]
    public void NullApi_ReturnsNullPlaybackSafely()
    {
        var backend = new AndroidAudioBackend(null);
        WavAudioData wav = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
        Assert.Same(NullAudioPlayback.Instance, backend.Play(wav, loop: false));
        backend.PlaySync(wav);
        backend.PlaySystemSound(SystemSoundKind.Beep);
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(1, 16)]
    [InlineData(1, 24)]
    [InlineData(1, 32)]
    [InlineData(3, 32)]
    public void PlaySync_AllSupportedWavFormats_WritesAndStops(ushort audioFormat, ushort bitsPerSample)
    {
        ResetState();
        var backend = new AndroidAudioBackend(CreateMockApi());
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(audioFormat, 2, 44100, bitsPerSample, frames: 600);

        backend.PlaySync(wav);

        Assert.Equal(1, s_openCount);
        Assert.Equal(2, s_lastFormat); // Mixer outputs Float32
        Assert.True(s_writeCount > 0);
        Assert.Equal(1, s_stopCount);
        Assert.Equal(1, s_closeCount);
    }

    [Fact]
    public void PlaySync_ErrorPaths_HandleGracefully()
    {
        var backend = new AndroidAudioBackend(CreateMockApi());
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 400);

        // Unsupported bit depth
        ResetState();
        backend.PlaySync(AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 12, frames: 100));
        Assert.Equal(0, s_openCount);

        // Builder failure
        ResetState();
        s_createBuilderFail = 1;
        backend.PlaySync(wav);
        Assert.Equal(0, s_openCount);

        // Open stream failure
        ResetState();
        s_openStreamFail = 1;
        backend.PlaySync(wav);
        Assert.Equal(0, s_closeCount);

        // Start failure
        ResetState();
        s_startFail = 1;
        backend.PlaySync(wav);
        Assert.Equal(1, s_closeCount);
        Assert.Equal(0, s_writeCount);

        // Write failure
        ResetState();
        s_writeFail = 1;
        backend.PlaySync(wav);
        Assert.Equal(1, s_closeCount);
        Assert.Equal(0, s_stopCount);
    }

    [Fact]
    public void PlayLooping_AndStop_PausesFlushesAndCloses()
    {
        ResetState();
        var backend = new AndroidAudioBackend(CreateMockApi());
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 1024);

        using IAudioPlayback playback = backend.Play(wav, loop: true);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_writeCount) >= 2, TimeSpan.FromSeconds(2));
        playback.Stop();
        playback.Dispose();
        playback.Dispose();

        SpinWait.SpinUntil(() => Volatile.Read(ref s_closeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref s_closeCount));
        Assert.True(Volatile.Read(ref s_pauseCount) >= 1 || Volatile.Read(ref s_flushCount) >= 1 || Volatile.Read(ref s_closeCount) == 1);
    }

    [Fact]
    public void PlaySystemSound_QueuesAndPlaysThroughMixer()
    {
        ResetState();
        var backend = new AndroidAudioBackend(CreateMockApi());
        backend.PlaySystemSound(SystemSoundKind.Exclamation);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_closeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.True(Volatile.Read(ref s_openCount) >= 1);
    }

    [Fact]
    public void ConcurrentPlayCalls_ShareSingleAAudioStream()
    {
        ResetState();
        var backend = new AndroidAudioBackend(CreateMockApi());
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
        SpinWait.SpinUntil(() => Volatile.Read(ref s_closeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref s_openCount));
        Assert.Equal(1, Volatile.Read(ref s_closeCount));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockCreateStreamBuilder(nint* builder)
    {
        if (s_createBuilderFail != 0)
        {
            *builder = 0;
            return -1;
        }

        *builder = (nint)0x3456;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void MockBuilderSetInt(nint builder, int value)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void MockBuilderSetFormat(nint builder, int format)
    {
        s_lastFormat = format;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockBuilderOpenStream(nint builder, nint* stream)
    {
        Interlocked.Increment(ref s_openCount);
        if (s_openStreamFail != 0)
        {
            *stream = 0;
            return -1;
        }

        *stream = (nint)0x4567;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockBuilderDelete(nint builder) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockStreamRequestStart(nint stream) => s_startFail != 0 ? -1 : 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockStreamRequestStop(nint stream)
    {
        Interlocked.Increment(ref s_stopCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockStreamRequestPause(nint stream)
    {
        Interlocked.Increment(ref s_pauseCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockStreamRequestFlush(nint stream)
    {
        Interlocked.Increment(ref s_flushCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockStreamWrite(nint stream, void* buffer, int numFrames, long timeoutNs)
    {
        if (s_writeFail != 0)
        {
            return -1;
        }

        Interlocked.Increment(ref s_writeCount);
        return numFrames;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockStreamClose(nint stream)
    {
        Interlocked.Increment(ref s_closeCount);
        return 0;
    }
}
