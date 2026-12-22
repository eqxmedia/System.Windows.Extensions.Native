using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed class AudioBackendProviderTests
{
    [Fact]
    public void SetBackend_OverridesAndRestoresDefaultBackend()
    {
        IAudioBackend defaultBackend = AudioBackendProvider.Current;
        Assert.NotNull(defaultBackend);

        var fake = new FakeAudioBackend();
        AudioBackendProvider.SetBackend(fake);
        try
        {
            Assert.Same(fake, AudioBackendProvider.Current);
        }
        finally
        {
            AudioBackendProvider.SetBackend(null);
        }

        Assert.Same(defaultBackend, AudioBackendProvider.Current);
    }
}
