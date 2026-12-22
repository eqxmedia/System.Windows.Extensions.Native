using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

public sealed class WavAudioDataTests
{
    [Fact]
    public void PcmSpanAndIsIeeeFloat_ReflectUnderlyingBuffer()
    {
        WavAudioData pcm = AlsaAudioBackendTests.CreateTestWav(1, 2, 44100, 16, frames: 32);
        Assert.False(pcm.IsIeeeFloat);
        Assert.Equal(pcm.DataLength, pcm.PcmSpan.Length);

        WavAudioData ieee = AlsaAudioBackendTests.CreateTestWav(3, 1, 48000, 32, frames: 16);
        Assert.True(ieee.IsIeeeFloat);
        Assert.Equal(ieee.DataLength, ieee.PcmSpan.Length);
    }
}
