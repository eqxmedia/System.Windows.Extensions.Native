#if !BROWSER
using System.Runtime.InteropServices;

namespace System.Media.Internals;

internal sealed unsafe class IosAudioBackend : IAudioBackend
{
    private const string ObjCLib = "/usr/lib/libobjc.A.dylib";
    private const string FoundationLib = "/System/Library/Frameworks/Foundation.framework/Foundation";
    private const string AVFoundationLib = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";

    private static int s_sessionInitialized;

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        EnsureAudioSessionActive();
        var player = new AppleAudioQueuePlayer(wav, loop);
        if (!player.Start())
        {
            player.Dispose();
            return NullAudioPlayback.Instance;
        }

        return player;
    }

    public void PlaySync(WavAudioData wav)
    {
        EnsureAudioSessionActive();
        using var player = new AppleAudioQueuePlayer(wav, loop: false);
        if (player.Start())
        {
            player.WaitForCompletion();
        }
    }

    public void PlaySystemSound(SystemSoundKind kind)
    {
        EnsureAudioSessionActive();
        uint soundId = kind switch
        {
            SystemSoundKind.Asterisk => 1007,    // SMS / Tri-tone alert
            SystemSoundKind.Exclamation => 1005, // Alarm / Alert
            SystemSoundKind.Hand => 1053,        // Error / Alert
            SystemSoundKind.Question => 1057,    // Pop / Tinker
            _ => 1057,
        };

        try
        {
            AppleAudioQueuePlayer.PlaySystemSound(soundId);
        }
        catch
        {
            Play(SystemSoundSynthesizer.Synthesize(kind), loop: false);
        }
    }

    private static void EnsureAudioSessionActive()
    {
        if (Interlocked.Exchange(ref s_sessionInitialized, 1) != 0)
        {
            return;
        }

        try
        {
            NativeLibrary.TryLoad(FoundationLib, out _);
            NativeLibrary.TryLoad(AVFoundationLib, out _);

            nint avAudioSessionClass = objc_getClass("AVAudioSession");
            if (avAudioSessionClass == 0)
            {
                return;
            }

            nint sharedSel = sel_registerName("sharedInstance");
            nint session = objc_msgSend(avAudioSessionClass, sharedSel);
            if (session == 0)
            {
                return;
            }

            nint nsStringClass = objc_getClass("NSString");
            nint stringWithUtf8Sel = sel_registerName("stringWithUTF8String:");
            nint categoryUtf8 = Marshal.StringToHGlobalAnsi("AVAudioSessionCategoryPlayback");
            try
            {
                nint categoryNsStr = objc_msgSend_IntPtr(nsStringClass, stringWithUtf8Sel, categoryUtf8);
                nint setCategorySel = sel_registerName("setCategory:error:");
                nint error = 0;
                objc_msgSend_IntPtr_OutIntPtr(session, setCategorySel, categoryNsStr, &error);

                nint setActiveSel = sel_registerName("setActive:error:");
                objc_msgSend_Bool_OutIntPtr(session, setActiveSel, true, &error);
            }
            finally
            {
                Marshal.FreeHGlobal(categoryUtf8);
            }
        }
        catch
        {
            // Continue with default iOS audio session if configuration fails.
        }
    }

    [DllImport(ObjCLib)]
    private static extern nint objc_getClass(string name);

    [DllImport(ObjCLib)]
    private static extern nint sel_registerName(string name);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend(nint receiver, nint selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend_IntPtr(nint receiver, nint selector, nint arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern byte objc_msgSend_IntPtr_OutIntPtr(nint receiver, nint selector, nint arg1, nint* error);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern byte objc_msgSend_Bool_OutIntPtr(nint receiver, nint selector, [MarshalAs(UnmanagedType.I1)] bool arg1, nint* error);
}
#endif
