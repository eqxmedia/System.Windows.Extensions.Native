using System.Collections.Generic;
using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed class IosAudioBackendTests
{
    [Fact]
    public void PlayPlaySyncAndSystemSounds_ActivateSessionOnceAndDispatchSoundIds()
    {
        int loadCalls = 0;
        int setCategoryCalls = 0;
        int setActiveCalls = 0;
        var soundIds = new List<uint>();

        var api = new IosAudioBackend.IosSessionApi
        {
            TryLoadFramework = _ =>
            {
                Interlocked.Increment(ref loadCalls);
                return true;
            },
            GetClass = name => name == "AVAudioSession" ? 0x100 : 0x200,
            RegisterSelector = _ => 0x300,
            MsgSend = (_, _) => 0x400,
            MsgSendIntPtr = (_, _, _) => 0x500,
            MsgSendIntPtrOutIntPtr = (nint _, nint _, nint _, out nint error) =>
            {
                error = 0;
                Interlocked.Increment(ref setCategoryCalls);
                return 1;
            },
            MsgSendBoolOutIntPtr = (nint _, nint _, bool _, out nint error) =>
            {
                error = 0;
                Interlocked.Increment(ref setActiveCalls);
                return 1;
            },
            PlaySystemSound = id => soundIds.Add(id),
        };

        var player = new AppleAudioQueuePlayer(api: null);
        var backend = new IosAudioBackend(player, api);
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 128);

        using IAudioPlayback playback = backend.Play(wav, loop: false);
        Assert.Same(NullAudioPlayback.Instance, playback);
        backend.PlaySync(wav);

        foreach (SystemSoundKind kind in Enum.GetValues<SystemSoundKind>())
        {
            backend.PlaySystemSound(kind);
        }

        // Session initialized exactly once despite multiple calls
        Assert.Equal(2, loadCalls);
        Assert.Equal(1, setCategoryCalls);
        Assert.Equal(1, setActiveCalls);

        Assert.Equal(5, soundIds.Count);
        Assert.Contains(1007u, soundIds);
        Assert.Contains(1005u, soundIds);
        Assert.Contains(1053u, soundIds);
        Assert.Contains(1057u, soundIds);
    }

    [Fact]
    public void SessionActivationEdgeCasesAndSystemSoundFallback_HandleGracefully()
    {
        var player = new AppleAudioQueuePlayer(api: null);
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 64);

        // 1) AVAudioSession class missing (returns 0)
        var noClassBackend = new IosAudioBackend(player, new IosAudioBackend.IosSessionApi
        {
            TryLoadFramework = _ => false,
            GetClass = _ => 0,
            PlaySystemSound = _ => throw new DllNotFoundException("simulated"),
        });
        noClassBackend.PlaySystemSound(SystemSoundKind.Hand);
        Assert.Same(NullAudioPlayback.Instance, noClassBackend.Play(wav, loop: false));

        // 2) sharedInstance returns 0
        var noSessionBackend = new IosAudioBackend(player, new IosAudioBackend.IosSessionApi
        {
            TryLoadFramework = _ => true,
            GetClass = _ => 0x100,
            RegisterSelector = _ => 0x300,
            MsgSend = (_, _) => 0,
        });
        noSessionBackend.PlaySync(wav);

        // 3) ObjC runtime throws exception during session setup
        var throwingBackend = new IosAudioBackend(player, new IosAudioBackend.IosSessionApi
        {
            TryLoadFramework = _ => throw new DllNotFoundException("simulated"),
        });
        throwingBackend.PlaySync(wav);

        // 4) Default constructor
        var defaultBackend = new IosAudioBackend();
        Assert.NotNull(defaultBackend);
    }
}
