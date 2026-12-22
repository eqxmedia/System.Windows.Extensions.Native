namespace System.Media.Internals;

internal interface IAudioPlayback : IDisposable
{
    void Stop();
}
