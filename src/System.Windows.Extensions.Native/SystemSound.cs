using System.Media.Internals;

namespace System.Media;

/// <summary>
/// Represents a system sound type.
/// </summary>
public class SystemSound
{
    private readonly SystemSoundKind _kind;

    internal SystemSound(SystemSoundKind kind)
    {
        _kind = kind;
    }

    /// <summary>
    /// Plays the system sound type.
    /// </summary>
    public void Play()
    {
        AudioBackendProvider.Current.PlaySystemSound(_kind);
    }
}
