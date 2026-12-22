using System.Media.Internals;

namespace System.Media;

/// <summary>
/// Retrieves sounds associated with a set of operating system sound-event types.
/// </summary>
public static class SystemSounds
{
    private static readonly SystemSound s_asterisk = new(SystemSoundKind.Asterisk);
    private static readonly SystemSound s_beep = new(SystemSoundKind.Beep);
    private static readonly SystemSound s_exclamation = new(SystemSoundKind.Exclamation);
    private static readonly SystemSound s_hand = new(SystemSoundKind.Hand);
    private static readonly SystemSound s_question = new(SystemSoundKind.Question);

    /// <summary>
    /// Gets the sound associated with the Asterisk program event in the current sound scheme.
    /// </summary>
    public static SystemSound Asterisk => s_asterisk;

    /// <summary>
    /// Gets the sound associated with the Beep program event in the current sound scheme.
    /// </summary>
    public static SystemSound Beep => s_beep;

    /// <summary>
    /// Gets the sound associated with the Exclamation program event in the current sound scheme.
    /// </summary>
    public static SystemSound Exclamation => s_exclamation;

    /// <summary>
    /// Gets the sound associated with the Hand program event in the current sound scheme.
    /// </summary>
    public static SystemSound Hand => s_hand;

    /// <summary>
    /// Gets the sound associated with the Question program event in the current sound scheme.
    /// </summary>
    public static SystemSound Question => s_question;
}
