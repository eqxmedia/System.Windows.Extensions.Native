#if !BROWSER
namespace System.Media.Internals;

internal sealed class MacOsAudioQueueBackend : IAudioBackend
{
    private const uint KSystemSoundIdUserPreferredAlert = 0x00001000;

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        var player = new AppleAudioQueuePlayer(wav, loop);
        if (!player.Start())
        {
            player.Dispose();
            return NullAudioPlayback.Instance;
        }

        return player;
    }

    public void PlaySync(WavAudioData wav)
    {
        using var player = new AppleAudioQueuePlayer(wav, loop: false);
        if (player.Start())
        {
            player.WaitForCompletion();
        }
    }

    public void PlaySystemSound(SystemSoundKind kind)
    {
        try
        {
            AppleAudioQueuePlayer.PlaySystemSound(KSystemSoundIdUserPreferredAlert);
        }
        catch
        {
            Play(SystemSoundSynthesizer.Synthesize(kind), loop: false);
        }
    }
}
#endif
