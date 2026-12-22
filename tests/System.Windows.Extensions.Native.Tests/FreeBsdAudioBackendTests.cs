using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed class FreeBsdAudioBackendTests
{
    [Fact]
    public void SelectsPulseThenOssThenNull()
    {
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 256);

        // PulseAudio preferred when available
        var withPulse = new FreeBsdAudioBackend(
            new PulseAudioBackend(PulseAudioBackendTests.CreateMockApi()),
            new OssAudioBackend(null));
        withPulse.PlaySync(wav);
        using IAudioPlayback p1 = withPulse.Play(wav, loop: false);
        p1.Stop();
        withPulse.PlaySystemSound(SystemSoundKind.Beep);

        // Falls back to OSS when Pulse is unavailable
        var withOss = new FreeBsdAudioBackend(
            new PulseAudioBackend(null),
            new OssAudioBackend(OssAudioBackendTests.CreateMockApi(), static () => true));
        withOss.PlaySync(wav);

        // Falls back to Null when neither is available
        var withNone = new FreeBsdAudioBackend(
            new PulseAudioBackend(null),
            new OssAudioBackend(null));
        Assert.Same(NullAudioPlayback.Instance, withNone.Play(wav, loop: false));
        withNone.PlaySync(wav);
        withNone.PlaySystemSound(SystemSoundKind.Beep);

        // Default constructor does not throw on any OS
        var defaultBsd = new FreeBsdAudioBackend();
        Assert.NotNull(defaultBsd);
    }
}
