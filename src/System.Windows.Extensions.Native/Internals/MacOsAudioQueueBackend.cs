#if !BROWSER
namespace System.Media.Internals;

internal sealed class MacOsAudioQueueBackend : IAudioBackend
{
    private const uint KSystemSoundIdUserPreferredAlert = 0x00001000;

    private readonly AppleAudioQueuePlayer _player;
    private readonly Action<uint> _playSystemSound;

    public MacOsAudioQueueBackend()
        : this(new AppleAudioQueuePlayer(), AppleAudioQueuePlayer.PlaySystemSound)
    {
    }

    internal MacOsAudioQueueBackend(AppleAudioQueuePlayer player, Action<uint> playSystemSound)
    {
        _player = player;
        _playSystemSound = playSystemSound;
    }

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        return _player.Play(wav, loop);
    }

    public void PlaySync(WavAudioData wav)
    {
        _player.PlaySync(wav);
    }

    public void PlaySystemSound(SystemSoundKind kind)
    {
        try
        {
            _playSystemSound(KSystemSoundIdUserPreferredAlert);
        }
        catch
        {
            Play(SystemSoundSynthesizer.Synthesize(kind), loop: false);
        }
    }
}
#endif
