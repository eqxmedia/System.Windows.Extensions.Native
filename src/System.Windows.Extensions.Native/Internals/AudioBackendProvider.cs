namespace System.Media.Internals;

internal static class AudioBackendProvider
{
    private static volatile IAudioBackend? s_overrideBackend;
    private static readonly Lazy<IAudioBackend> s_defaultBackend = new(CreateDefaultBackend);

    public static IAudioBackend Current => s_overrideBackend ?? s_defaultBackend.Value;

    public static void SetBackend(IAudioBackend? backend)
    {
        s_overrideBackend = backend;
    }

#if BROWSER
    private static BrowserAudioBackend CreateDefaultBackend()
    {
        return new BrowserAudioBackend();
    }
#else
    private static IAudioBackend CreateDefaultBackend()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsAudioBackend();
        }

        if (OperatingSystem.IsAndroid())
        {
            return new AndroidAudioBackend();
        }

        if (OperatingSystem.IsIOS())
        {
            return new IosAudioBackend();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacOsAudioQueueBackend();
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxAudioBackend();
        }

        if (OperatingSystem.IsFreeBSD())
        {
            return new FreeBsdAudioBackend();
        }

        return NullAudioBackend.Instance;
    }
#endif
}
