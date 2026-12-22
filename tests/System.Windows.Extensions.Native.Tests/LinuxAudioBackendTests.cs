using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed class LinuxAudioBackendTests
{
    [Fact]
    public void SelectsPulseThenAlsaThenOssThenNull()
    {
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 256);

        // PulseAudio preferred when available
        var withPulse = new LinuxAudioBackend(
            new PulseAudioBackend(PulseAudioBackendTests.CreateMockApi()),
            new AlsaAudioBackend(null),
            new OssAudioBackend(null));
        withPulse.PlaySync(wav);
        using IAudioPlayback p1 = withPulse.Play(wav, loop: false);
        p1.Stop();
        withPulse.PlaySystemSound(SystemSoundKind.Beep);

        // Falls back to ALSA when Pulse is unavailable
        var withAlsa = new LinuxAudioBackend(
            new PulseAudioBackend(null),
            new AlsaAudioBackend(AlsaAudioBackendTests.CreateMockApi()),
            new OssAudioBackend(null));
        withAlsa.PlaySync(wav);

        // Falls back to OSS when Pulse & ALSA are unavailable
        var withOss = new LinuxAudioBackend(
            new PulseAudioBackend(null),
            new AlsaAudioBackend(null),
            new OssAudioBackend(OssAudioBackendTests.CreateMockApi(), static () => true));
        withOss.PlaySync(wav);

        // Falls back to Null when none are available
        var withNone = new LinuxAudioBackend(
            new PulseAudioBackend(null),
            new AlsaAudioBackend(null),
            new OssAudioBackend(null));
        Assert.Same(NullAudioPlayback.Instance, withNone.Play(wav, loop: false));
        withNone.PlaySync(wav);
        withNone.PlaySystemSound(SystemSoundKind.Beep);

        // Default constructor does not throw on any OS
        var defaultLinux = new LinuxAudioBackend();
        Assert.NotNull(defaultLinux);
    }
}
