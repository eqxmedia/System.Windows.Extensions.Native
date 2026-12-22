namespace System.Media.Internals;

internal interface IAudioBackend
{
    IAudioPlayback Play(WavAudioData wav, bool loop);

    void PlaySync(WavAudioData wav);

    void PlaySystemSound(SystemSoundKind kind);
}
