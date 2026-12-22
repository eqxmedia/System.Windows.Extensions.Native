using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed class WindowsAudioBackendTests
{
    [Fact]
    public void PlaySyncPlayLoopingAndSystemSounds_WorkOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var backend = new WindowsAudioBackend();
        WavAudioData shortSilent = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 256);

        backend.PlaySync(shortSilent);

        using IAudioPlayback looping = backend.Play(shortSilent, loop: true);
        Thread.Sleep(25);
        looping.Stop();
        looping.Dispose();
        looping.Dispose();

        // Empty data path
        WavAudioData empty = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 0);
        backend.PlaySync(empty);

        foreach (SystemSoundKind kind in Enum.GetValues<SystemSoundKind>())
        {
            backend.PlaySystemSound(kind);
        }
    }

    [Fact]
    public void ConcurrentPlayCalls_MixesAndCompletesOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var backend = new WindowsAudioBackend();
        WavAudioData loopWav = AlsaAudioBackendTests.CreateTestWav(1, 2, 44100, 16, frames: 2048);
        WavAudioData sfxWav = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 256);

        using IAudioPlayback music = backend.Play(loopWav, loop: true);
        using IAudioPlayback sfx1 = backend.Play(sfxWav, loop: false);
        using IAudioPlayback sfx2 = backend.Play(sfxWav, loop: false);
        backend.PlaySync(sfxWav);

        music.Stop();
        music.Dispose();
    }
}
