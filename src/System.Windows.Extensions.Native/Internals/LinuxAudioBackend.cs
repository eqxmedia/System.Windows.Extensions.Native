#if !BROWSER
namespace System.Media.Internals;

internal sealed class LinuxAudioBackend : IAudioBackend
{
    private readonly IAudioBackend _activeBackend;

    public LinuxAudioBackend()
        : this(new PulseAudioBackend(), new AlsaAudioBackend(), new OssAudioBackend())
    {
    }

    internal LinuxAudioBackend(PulseAudioBackend pulse, AlsaAudioBackend alsa, OssAudioBackend oss)
    {
        if (pulse.IsAvailable)
        {
            _activeBackend = pulse;
            return;
        }

        if (alsa.IsAvailable)
        {
            _activeBackend = alsa;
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
