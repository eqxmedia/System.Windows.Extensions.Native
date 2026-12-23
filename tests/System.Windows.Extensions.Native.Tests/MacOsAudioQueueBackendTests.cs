using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed class MacOsAudioQueueBackendTests
{
    [Fact]
    public void PlayPlaySyncAndPlaySystemSound_DelegateToPlayerAndFallbackOnError()
    {
        var player = new AppleAudioQueuePlayer(api: null);
        uint lastSoundId = 0;
        var backend = new MacOsAudioQueueBackend(player, soundId => lastSoundId = soundId);

        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 128);

        using IAudioPlayback playback = backend.Play(wav, loop: false);
        Assert.Same(NullAudioPlayback.Instance, playback);

        backend.PlaySync(wav);

        backend.PlaySystemSound(SystemSoundKind.Asterisk);
        Assert.Equal(0x00001000u, lastSoundId);

        // Exception in native PlaySystemSound falls back to synthesized Play
        var fallbackBackend = new MacOsAudioQueueBackend(player, _ => throw new DllNotFoundException("simulated"));
        fallbackBackend.PlaySystemSound(SystemSoundKind.Beep);

        // Default constructor succeeds even when AudioToolbox is unavailable
        var defaultBackend = new MacOsAudioQueueBackend();
        Assert.NotNull(defaultBackend);
    }
}
