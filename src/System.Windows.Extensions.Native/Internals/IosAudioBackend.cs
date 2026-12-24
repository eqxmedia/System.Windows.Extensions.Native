#if !BROWSER
using System.Runtime.InteropServices;

namespace System.Media.Internals;

internal sealed class IosAudioBackend : IAudioBackend
{
    private const string ObjCLib = "/usr/lib/libobjc.A.dylib";
    private const string FoundationLib = "/System/Library/Frameworks/Foundation.framework/Foundation";
    private const string AVFoundationLib = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";

    private static int s_sessionInitialized;

    private readonly AppleAudioQueuePlayer _player = new();

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        EnsureAudioSessionActive();
        return _player.Play(wav, loop);
    }

    public void PlaySync(WavAudioData wav)
    {
        EnsureAudioSessionActive();
        _player.PlaySync(wav);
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
<<<<<<< Updated upstream
                nint categoryNsStr = objc_msgSend_IntPtr(nsStringClass, stringWithUtf8Sel, categoryUtf8);
                nint setCategorySel = sel_registerName("setCategory:error:");
                nint error = 0;
                objc_msgSend_IntPtr_OutIntPtr(session, setCategorySel, categoryNsStr, &error);

                nint setActiveSel = sel_registerName("setActive:error:");
                objc_msgSend_Bool_OutIntPtr(session, setActiveSel, true, &error);
=======
                nint categoryNsStr = _api.MsgSendIntPtr(nsStringClass, stringWithUtf8Sel, categoryUtf8);
                nint setCategorySel = _api.RegisterSelector("setCategory:error:");
                _api.MsgSendIntPtrOutIntPtr(session, setCategorySel, categoryNsStr, out _);

                nint setActiveSel = _api.RegisterSelector("setActive:error:");
                _api.MsgSendBoolOutIntPtr(session, setActiveSel, true, out _);
>>>>>>> Stashed changes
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

<<<<<<< Updated upstream
=======
    internal delegate byte MsgSendIntPtrOutIntPtrDelegate(nint receiver, nint selector, nint arg1, out nint error);
    internal delegate byte MsgSendBoolOutIntPtrDelegate(nint receiver, nint selector, bool arg1, out nint error);

    internal sealed class IosSessionApi
    {
        public Func<string, bool> TryLoadFramework { get; init; } = static path => NativeLibrary.TryLoad(path, out _);
        public Func<string, nint> GetClass { get; init; } = objc_getClass;
        public Func<string, nint> RegisterSelector { get; init; } = sel_registerName;
        public Func<nint, nint, nint> MsgSend { get; init; } = objc_msgSend;
        public Func<nint, nint, nint, nint> MsgSendIntPtr { get; init; } = objc_msgSend_IntPtr;
        public MsgSendIntPtrOutIntPtrDelegate MsgSendIntPtrOutIntPtr { get; init; } = objc_msgSend_IntPtr_OutIntPtr;
        public MsgSendBoolOutIntPtrDelegate MsgSendBoolOutIntPtr { get; init; } = objc_msgSend_Bool_OutIntPtr;
        public Action<uint> PlaySystemSound { get; init; } = AppleAudioQueuePlayer.PlaySystemSound;
    }

>>>>>>> Stashed changes
    [DllImport(ObjCLib)]
    private static extern nint objc_getClass(string name);

    [DllImport(ObjCLib)]
    private static extern nint sel_registerName(string name);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend(nint receiver, nint selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend_IntPtr(nint receiver, nint selector, nint arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern byte objc_msgSend_IntPtr_OutIntPtr(nint receiver, nint selector, nint arg1, out nint error);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern byte objc_msgSend_Bool_OutIntPtr(nint receiver, nint selector, [MarshalAs(UnmanagedType.I1)] bool arg1, out nint error);
}
#endif
