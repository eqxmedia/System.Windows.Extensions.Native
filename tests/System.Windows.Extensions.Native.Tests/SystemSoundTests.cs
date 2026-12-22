using System.Media;
using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed class SystemSoundTests
{
    [Fact]
    public void BinaryCompatibility_MatchesDotNetSystemSound()
    {
        Type soundType = typeof(SystemSound);
        Assert.Equal("System.Media", soundType.Namespace);
        Assert.False(soundType.IsSealed);
    }

    [Fact]
    public void Play_DelegatesToActiveBackend()
    {
        var fakeBackend = new FakeAudioBackend();
        AudioBackendProvider.SetBackend(fakeBackend);
        try
        {
            var sound = new SystemSound(SystemSoundKind.Exclamation);
            sound.Play();
            Assert.Equal(SystemSoundKind.Exclamation, fakeBackend.LastSystemSound);
        }
        finally
        {
            AudioBackendProvider.SetBackend(null);
        }
    }
}
