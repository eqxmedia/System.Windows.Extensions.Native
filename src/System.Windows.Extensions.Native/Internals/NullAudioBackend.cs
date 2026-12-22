namespace System.Media.Internals;

internal sealed class NullAudioBackend : IAudioBackend
{
    public static readonly NullAudioBackend Instance = new();

    public IAudioPlayback Play(WavAudioData wav, bool loop) => NullAudioPlayback.Instance;

    public void PlaySync(WavAudioData wav)
    {
    }

    public void PlaySystemSound(SystemSoundKind kind)
    {
    }
}
