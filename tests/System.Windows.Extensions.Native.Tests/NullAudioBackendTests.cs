using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

public sealed class NullAudioBackendTests
{
    [Fact]
    public void Operations_AreNoOpsAndReturnNullPlayback()
    {
        WavAudioData wav = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
        IAudioPlayback playback = NullAudioBackend.Instance.Play(wav, loop: true);
        Assert.Same(NullAudioPlayback.Instance, playback);
        NullAudioBackend.Instance.PlaySync(wav);
        NullAudioBackend.Instance.PlaySystemSound(SystemSoundKind.Hand);
    }
}
