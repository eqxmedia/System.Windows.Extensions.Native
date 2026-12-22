using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

public sealed class NullAudioPlaybackTests
{
    [Fact]
    public void StopAndDispose_AreSafeNoOps()
    {
        NullAudioPlayback.Instance.Stop();
        NullAudioPlayback.Instance.Dispose();
    }
}
