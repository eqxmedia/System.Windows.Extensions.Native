using System.Media;
using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed class SystemSoundsTests
{
    [Fact]
    public void BinaryCompatibility_MatchesDotNetSystemSounds()
    {
        Type soundsType = typeof(SystemSounds);
        Assert.Equal("System.Media", soundsType.Namespace);
        Assert.True(soundsType.IsAbstract && soundsType.IsSealed);
        Assert.NotNull(SystemSounds.Asterisk);
        Assert.NotNull(SystemSounds.Beep);
        Assert.NotNull(SystemSounds.Exclamation);
        Assert.NotNull(SystemSounds.Hand);
        Assert.NotNull(SystemSounds.Question);
    }

    [Fact]
    public void Play_RoutesEachSystemSoundKindToBackend()
    {
        var fakeBackend = new FakeAudioBackend();
        AudioBackendProvider.SetBackend(fakeBackend);
        try
        {
            SystemSounds.Asterisk.Play();
            Assert.Equal(SystemSoundKind.Asterisk, fakeBackend.LastSystemSound);

            SystemSounds.Beep.Play();
            Assert.Equal(SystemSoundKind.Beep, fakeBackend.LastSystemSound);

            SystemSounds.Exclamation.Play();
            Assert.Equal(SystemSoundKind.Exclamation, fakeBackend.LastSystemSound);

            SystemSounds.Hand.Play();
            Assert.Equal(SystemSoundKind.Hand, fakeBackend.LastSystemSound);

            SystemSounds.Question.Play();
            Assert.Equal(SystemSoundKind.Question, fakeBackend.LastSystemSound);
        }
        finally
        {
            AudioBackendProvider.SetBackend(null);
        }
    }
}
