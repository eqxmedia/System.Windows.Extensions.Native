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
}
