using System.Buffers.Binary;
using System.Media.Internals;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed unsafe class AlsaAudioBackendTests
{
    private static int s_openResult;
    private static int s_setParamsResult;
    private static int s_failFirstWrite;
    private static int s_recoverResult;
    private static int s_openCount;
    private static int s_writeCount;
    private static int s_recoverCount;
    private static int s_drainCount;
    private static int s_dropCount;
    private static int s_closeCount;
    private static int s_lastFormat;

    private static void ResetState()
    {
        s_openResult = 0;
        s_setParamsResult = 0;
        s_failFirstWrite = 0;
        s_recoverResult = 0;
        s_openCount = 0;
        s_writeCount = 0;
        s_recoverCount = 0;
        s_drainCount = 0;
        s_dropCount = 0;
        s_closeCount = 0;
        s_lastFormat = -1;
    }

    internal static AlsaAudioBackend.AlsaApi CreateMockApi()
    {
        return new AlsaAudioBackend.AlsaApi
        {
            PcmOpen = &MockPcmOpen,
            PcmSetParams = &MockPcmSetParams,
            PcmWriteI = &MockPcmWriteI,
            PcmRecover = &MockPcmRecover,
            PcmDrain = &MockPcmDrain,
            PcmDrop = &MockPcmDrop,
            PcmClose = &MockPcmClose,
        };
    }

    [Fact]
    public void NullApi_ReturnsNullPlaybackAndIsUnavailable()
    {
        var backend = new AlsaAudioBackend(null);
        Assert.False(backend.IsAvailable);

        WavAudioData wav = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
        IAudioPlayback playback = backend.Play(wav, loop: false);
        Assert.Same(NullAudioPlayback.Instance, playback);
        backend.PlaySync(wav);
        backend.PlaySystemSound(SystemSoundKind.Beep);
    }

    [Fact]
    public void DefaultConstructor_DoesNotThrowOnNonLinux()
    {
        var backend = new AlsaAudioBackend();
        if (OperatingSystem.IsWindows())
        {
            Assert.False(backend.IsAvailable);
        }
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
        var backend = new AlsaAudioBackend(CreateMockApi());
        Assert.True(backend.IsAvailable);

        WavAudioData wav = CreateTestWav(audioFormat, 2, 44100, bitsPerSample, frames: 600);
        backend.PlaySync(wav);

        Assert.Equal(1, s_openCount);
        Assert.Equal(2, s_lastFormat); // Mixer outputs S16_LE
        Assert.True(s_writeCount > 0);
        Assert.Equal(1, s_drainCount);
        Assert.Equal(1, s_closeCount);
    }

    [Fact]
    public void PlaySync_UnderrunRecoversAndContinues()
    {
        ResetState();
        s_failFirstWrite = 1;
        var backend = new AlsaAudioBackend(CreateMockApi());

        WavAudioData wav = CreateTestWav(1, 1, 44100, 16, frames: 400);
        backend.PlaySync(wav);

        Assert.Equal(1, s_recoverCount);
        Assert.Equal(1, s_drainCount);
        Assert.Equal(1, s_closeCount);
    }

    [Fact]
    public void PlaySync_ErrorPaths_HandleGracefully()
    {
        WavAudioData wav = CreateTestWav(1, 1, 44100, 16, frames: 400);
        var backend = new AlsaAudioBackend(CreateMockApi());

        // Unsupported bit depth
        ResetState();
        backend.PlaySync(CreateTestWav(1, 1, 44100, 12, frames: 100));
        Assert.Equal(0, s_openCount);

        // Open failure
        ResetState();
        s_openResult = -1;
        backend.PlaySync(wav);
        Assert.Equal(0, s_closeCount);

        // SetParams failure
        ResetState();
        s_setParamsResult = -1;
        backend.PlaySync(wav);
        Assert.Equal(1, s_closeCount);
        Assert.Equal(0, s_drainCount);

        // Unrecoverable write failure
        ResetState();
        s_failFirstWrite = 1;
        s_recoverResult = -1;
        backend.PlaySync(wav);
        Assert.Equal(1, s_recoverCount);
        Assert.Equal(1, s_closeCount);
    }

    [Fact]
    public void PlayLooping_AndStop_DropsAndClosesCleanly()
    {
        ResetState();
        var backend = new AlsaAudioBackend(CreateMockApi());
        WavAudioData wav = CreateTestWav(1, 1, 44100, 16, frames: 1024);

        using IAudioPlayback playback = backend.Play(wav, loop: true);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_writeCount) >= 2, TimeSpan.FromSeconds(2));
        playback.Stop();
        playback.Dispose();
        playback.Dispose(); // idempotent

        SpinWait.SpinUntil(() => Volatile.Read(ref s_closeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.True(Volatile.Read(ref s_dropCount) >= 1 || Volatile.Read(ref s_closeCount) >= 1);
    }

    [Fact]
    public void PlaySystemSound_TriggersPlayback()
    {
        ResetState();
        var backend = new AlsaAudioBackend(CreateMockApi());
        backend.PlaySystemSound(SystemSoundKind.Asterisk);
        SpinWait.SpinUntil(() => Volatile.Read(ref s_closeCount) >= 1, TimeSpan.FromSeconds(2));
        Assert.True(Volatile.Read(ref s_openCount) >= 1);
    }

    [Fact]
    public void ConcurrentPlayCalls_ShareSingleAlsaStream()
    {
        ResetState();
        var backend = new AlsaAudioBackend(CreateMockApi());
        WavAudioData loopWav = CreateTestWav(1, 2, 44100, 16, frames: 2048);
        WavAudioData sfxWav = CreateTestWav(1, 1, 22050, 16, frames: 600);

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

    internal static WavAudioData CreateTestWav(ushort audioFormat, ushort channels, int sampleRate, ushort bitsPerSample, int frames)
    {
        ushort blockAlign = (ushort)Math.Max(1, channels * ((bitsPerSample + 7) / 8));
        int dataLen = frames * blockAlign;
        byte[] bytes = new byte[44 + dataLen];
        Span<byte> span = bytes;
        "RIFF"u8.CopyTo(span[0..4]);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..8], 36 + dataLen);
        "WAVE"u8.CopyTo(span[8..12]);
        "fmt "u8.CopyTo(span[12..16]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..20], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..22], audioFormat);
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..24], channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..28], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..32], sampleRate * blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..34], blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..36], bitsPerSample);
        "data"u8.CopyTo(span[36..40]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..44], dataLen);
        return WavParser.Parse(bytes);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockPcmOpen(nint* handle, nint name, int stream, int mode)
    {
        Interlocked.Increment(ref s_openCount);
        if (s_openResult < 0)
        {
            *handle = 0;
            return s_openResult;
        }

        *handle = (nint)0x1234;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockPcmSetParams(nint handle, int format, int access, uint channels, uint rate, int softResample, uint latency)
    {
        s_lastFormat = format;
        return s_setParamsResult;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint MockPcmWriteI(nint handle, void* buffer, nuint frames)
    {
        if (Interlocked.Exchange(ref s_failFirstWrite, 0) == 1)
        {
            return -32; // -EPIPE
        }

        Interlocked.Increment(ref s_writeCount);
        return (nint)frames;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockPcmRecover(nint handle, int err, int silent)
    {
        Interlocked.Increment(ref s_recoverCount);
        return s_recoverResult;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockPcmDrain(nint handle)
    {
        Interlocked.Increment(ref s_drainCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockPcmDrop(nint handle)
    {
        Interlocked.Increment(ref s_dropCount);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MockPcmClose(nint handle)
    {
        Interlocked.Increment(ref s_closeCount);
        return 0;
    }
}
