using System.Media.Internals;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed unsafe class OssAudioBackendTests
{
    private static int s_openFail;
    private static int s_ioctlFailStep;
    private static int s_ioctlCount;
    private static int s_writeFail;
    private static int s_openCount;
    private static int s_writeCount;
    private static int s_voidIoctlCount;
    private static int s_closeCount;
    private static int s_lastFormat;

    private static void ResetState()
    {
        s_openFail = 0;
        s_ioctlFailStep = 0;
        s_ioctlCount = 0;
        s_writeFail = 0;
        s_openCount = 0;
        s_writeCount = 0;
        s_voidIoctlCount = 0;
        s_closeCount = 0;
        s_lastFormat = -1;
    }

    internal static OssAudioBackend.OssApi CreateMockApi()
    {
        return new OssAudioBackend.OssApi
        {
            Open = &MockOpen,
            Write = &MockWrite,
            IoctlInt = &MockIoctlInt,
            IoctlVoid = &MockIoctlVoid,
            Close = &MockClose,
        };
    }

    [Fact]
    public void NullApi_AndMissingDevice_AreUnavailable()
    {
        var nullBackend = new OssAudioBackend(null);
        Assert.False(nullBackend.IsAvailable);
        WavAudioData wav = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
        Assert.Same(NullAudioPlayback.Instance, nullBackend.Play(wav, loop: false));
        nullBackend.PlaySync(wav);
        nullBackend.PlaySystemSound(SystemSoundKind.Beep);

        var noDevice = new OssAudioBackend(CreateMockApi(), static () => false);
        Assert.False(noDevice.IsAvailable);

        var withDevice = new OssAudioBackend(CreateMockApi(), static () => true);
        Assert.True(withDevice.IsAvailable);
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(1, 16)]
    [InlineData(1, 24)]
    [InlineData(1, 32)]
    [InlineData(3, 32)]
    public void PlaySync_AllSupportedWavFormats_WritesAndSyncs(ushort audioFormat, ushort bitsPerSample)
    {
        ResetState();
        var backend = new OssAudioBackend(CreateMockApi(), static () => true);
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(audioFormat, 2, 44100, bitsPerSample, frames: 600);

        backend.PlaySync(wav);

        Assert.Equal(1, s_openCount);
        Assert.Equal(0x00000010, s_lastFormat); // Mixer outputs S16_LE
        Assert.True(s_writeCount > 0);
        Assert.Equal(1, s_voidIoctlCount);
        Assert.Equal(1, s_closeCount);
    }

    [Fact]
    public void PlaySync_ErrorPaths_HandleGracefully()
    {
        var backend = new OssAudioBackend(CreateMockApi(), static () => true);
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 400);

        // Unsupported bit depth
        ResetState();
        backend.PlaySync(AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 12, frames: 100));
        Assert.Equal(0, s_openCount);

        // Open failure
        ResetState();
        s_openFail = 1;
        backend.PlaySync(wav);
        Assert.Equal(0, s_closeCount);

        // ioctl failures on format, channels, and speed
        for (int failStep = 1; failStep <= 3; failStep++)
        {
            ResetState();
            s_ioctlFailStep = failStep;
            backend.PlaySync(wav);
            Assert.Equal(1, s_closeCount);
            Assert.Equal(0, s_writeCount);
        }

        // Write failure
        ResetState();
        s_writeFail = 1;
        backend.PlaySync(wav);
        Assert.Equal(1, s_closeCount);
    }

    [Fact]
    public void PlayLooping_AndStop_ResetsAndCloses()
    {
        ResetState();
        var backend = new OssAudioBackend(CreateMockApi(), static () => true);
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 1024);

        using IAudioPlayback playback = backend.Play(wav, loop: true);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_writeCount) >= 2, TimeSpan.FromSeconds(2));
        playback.Stop();
        playback.Dispose();
        playback.Dispose();

        SpinWait.SpinUntil(() => Volatile.Read(ref s_closeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref s_closeCount));
    }

    [Fact]
    public void PlaySystemSound_TriggersPlayback()
    {
        ResetState();
        var backend = new OssAudioBackend(CreateMockApi(), static () => true);
        backend.PlaySystemSound(SystemSoundKind.Question);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_closeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.True(Volatile.Read(ref s_openCount) >= 1);
    }

    [Fact]
    public void ConcurrentPlayCalls_ShareSingleOssDevice()
    {
        ResetState();
        var backend = new OssAudioBackend(CreateMockApi(), static () => true);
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
    private static int MockOpen(nint path, int flags)
    {
        Interlocked.Increment(ref s_openCount);
        return s_openFail != 0 ? -1 : 42;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint MockWrite(int fd, void* buffer, nuint length)
    {
        if (s_writeFail != 0)
        {
            return -1;
        }

        Interlocked.Increment(ref s_writeCount);
        return (nint)length;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockIoctlInt(int fd, nuint request, int* value)
    {
        int step = Interlocked.Increment(ref s_ioctlCount);
        if (step == 1)
        {
            s_lastFormat = *value;
        }

        return step == s_ioctlFailStep ? -1 : 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockIoctlVoid(int fd, nuint request)
    {
        Interlocked.Increment(ref s_voidIoctlCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockClose(int fd)
    {
        Interlocked.Increment(ref s_closeCount);
        return 0;
    }
}
