using System.Media.Internals;

namespace System.Windows.Extensions.Native.Tests;

internal sealed class FakeAudioBackend : IAudioBackend
{
    private int _playCalls;
    private int _playSyncCalls;
    private int _stopCalls;

    public int PlayCalls => Volatile.Read(ref _playCalls);
    public int PlaySyncCalls => Volatile.Read(ref _playSyncCalls);
    public int StopCalls => Volatile.Read(ref _stopCalls);
    public bool LastLoop { get; private set; }
    public SystemSoundKind? LastSystemSound { get; private set; }

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        Interlocked.Increment(ref _playCalls);
        LastLoop = loop;
        return new FakePlayback(() => Interlocked.Increment(ref _stopCalls));
    }

    public void PlaySync(WavAudioData wav) => Interlocked.Increment(ref _playSyncCalls);

    public void PlaySystemSound(SystemSoundKind kind) => LastSystemSound = kind;

    private sealed class FakePlayback(Action onStop) : IAudioPlayback
    {
        private int _stopped;

        public void Stop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) == 0)
            {
                onStop();
            }
        }

        public void Dispose() => Stop();
    }
}
