using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

public sealed class SystemSoundSynthesizerTests
{
    [Fact]
    public void Synthesize_AllKinds_ProduceValidMono16BitPcm()
    {
        foreach (SystemSoundKind kind in Enum.GetValues<SystemSoundKind>())
        {
            WavAudioData wav = SystemSoundSynthesizer.Synthesize(kind);
            Assert.Equal((ushort)1, wav.AudioFormat);
            Assert.Equal((ushort)1, wav.Channels);
            Assert.Equal(44100, wav.SampleRate);
            Assert.Equal((ushort)16, wav.BitsPerSample);
            Assert.True(wav.DataLength > 0);
        }
    }

    [Fact]
    public void Synthesize_ReturnsCachedInstanceAcrossCalls()
    {
        WavAudioData first = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Asterisk);
        WavAudioData second = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Asterisk);
        Assert.Same(first, second);
    }
}
