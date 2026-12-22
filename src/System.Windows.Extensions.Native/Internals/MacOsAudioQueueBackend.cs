#if !BROWSER
namespace System.Media.Internals;

internal sealed class MacOsAudioQueueBackend : IAudioBackend
{
    private const uint KSystemSoundIdUserPreferredAlert = 0x00001000;

    private readonly AppleAudioQueuePlayer _player = new();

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
            AppleAudioQueuePlayer.PlaySystemSound(KSystemSoundIdUserPreferredAlert);
        }
        catch
        {
            Play(SystemSoundSynthesizer.Synthesize(kind), loop: false);
        }
    }
}
#endif
