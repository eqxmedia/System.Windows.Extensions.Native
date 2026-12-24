using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

public sealed class NullAudioPlaybackTests
{
    [Fact]
    public void StopAndDispose_AreSafeNoOps()
    {
        NullAudioPlayback instance = NullAudioPlayback.Instance;
        instance.Stop();
        instance.Dispose();
        Assert.Same(NullAudioPlayback.Instance, instance);
    }
}
