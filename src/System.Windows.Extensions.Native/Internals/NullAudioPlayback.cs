namespace System.Media.Internals;

internal sealed class NullAudioPlayback : IAudioPlayback
{
    public static readonly NullAudioPlayback Instance = new();

    public void Stop()
    {
    }

    public void Dispose()
    {
    }
}
