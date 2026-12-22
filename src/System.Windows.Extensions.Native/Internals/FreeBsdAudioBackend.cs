#if !BROWSER
namespace System.Media.Internals;

internal sealed class FreeBsdAudioBackend : IAudioBackend
{
    private readonly IAudioBackend _activeBackend;

    public FreeBsdAudioBackend()
        : this(new PulseAudioBackend(), new OssAudioBackend())
    {
    }

    internal FreeBsdAudioBackend(PulseAudioBackend pulse, OssAudioBackend oss)
    {
        if (pulse.IsAvailable)
        {
            _activeBackend = pulse;
            return;
        }

        if (oss.IsAvailable)
        {
            _activeBackend = oss;
            return;
        }

        _activeBackend = NullAudioBackend.Instance;
    }

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        return _activeBackend.Play(wav, loop);
    }

    public void PlaySync(WavAudioData wav)
    {
        _activeBackend.PlaySync(wav);
    }

    public void PlaySystemSound(SystemSoundKind kind)
    {
        _activeBackend.PlaySystemSound(kind);
    }
}
#endif
