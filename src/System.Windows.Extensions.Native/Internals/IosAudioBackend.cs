#if !BROWSER
using System.Runtime.InteropServices;

namespace System.Media.Internals;

internal sealed partial class IosAudioBackend : IAudioBackend
{
    private const string ObjCLib = "/usr/lib/libobjc.A.dylib";
    private const string FoundationLib = "/System/Library/Frameworks/Foundation.framework/Foundation";
    private const string AVFoundationLib = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";

    private static readonly IosSessionApi s_defaultApi = new();

    private readonly AppleAudioQueuePlayer _player;
    private readonly IosSessionApi _api;
    private int _sessionInitialized;

    public IosAudioBackend()
        : this(new AppleAudioQueuePlayer(), s_defaultApi)
    {
    }

    internal IosAudioBackend(AppleAudioQueuePlayer player, IosSessionApi api)
    {
        _player = player;
        _api = api;
    }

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
            _api.PlaySystemSound(soundId);
        }
        catch
        {
            Play(SystemSoundSynthesizer.Synthesize(kind), loop: false);
        }
    }

    private void EnsureAudioSessionActive()
    {
        if (Interlocked.Exchange(ref _sessionInitialized, 1) != 0)
        {
            return;
        }

        try
        {
            _api.TryLoadFramework(FoundationLib);
            _api.TryLoadFramework(AVFoundationLib);

            nint avAudioSessionClass = _api.GetClass("AVAudioSession");
            if (avAudioSessionClass == 0)
            {
                return;
            }

            nint sharedSel = _api.RegisterSelector("sharedInstance");
            nint session = _api.MsgSend(avAudioSessionClass, sharedSel);
            if (session == 0)
            {
                return;
            }

            nint nsStringClass = _api.GetClass("NSString");
            nint stringWithUtf8Sel = _api.RegisterSelector("stringWithUTF8String:");
            nint categoryUtf8 = Marshal.StringToHGlobalAnsi("AVAudioSessionCategoryPlayback");
            try
            {
                nint categoryNsStr = _api.MsgSendIntPtr(nsStringClass, stringWithUtf8Sel, categoryUtf8);
                nint setCategorySel = _api.RegisterSelector("setCategory:error:");
                _api.MsgSendIntPtrOutIntPtr(session, setCategorySel, categoryNsStr, out _);

                nint setActiveSel = _api.RegisterSelector("setActive:error:");
                _api.MsgSendBoolOutIntPtr(session, setActiveSel, true, out _);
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

    internal delegate byte MsgSendIntPtrOutIntPtrDelegate(nint receiver, nint selector, nint arg1, out nint error);
    internal delegate byte MsgSendBoolOutIntPtrDelegate(nint receiver, nint selector, bool arg1, out nint error);

    internal sealed partial class IosSessionApi
    {
        public Func<string, bool> TryLoadFramework { get; init; } = static path => NativeLibrary.TryLoad(path, out _);
        public Func<string, nint> GetClass { get; init; } = objc_getClass;
        public Func<string, nint> RegisterSelector { get; init; } = sel_registerName;
        public Func<nint, nint, nint> MsgSend { get; init; } = objc_msgSend;
        public Func<nint, nint, nint, nint> MsgSendIntPtr { get; init; } = objc_msgSend_IntPtr;
        public MsgSendIntPtrOutIntPtrDelegate MsgSendIntPtrOutIntPtr { get; init; } = objc_msgSend_IntPtr_OutIntPtr;
        public MsgSendBoolOutIntPtrDelegate MsgSendBoolOutIntPtr { get; init; } = objc_msgSend_Bool_OutIntPtr;
        public Action<uint> PlaySystemSound { get; init; } = AppleAudioQueuePlayer.PlaySystemSound;

        [LibraryImport(ObjCLib, StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint objc_getClass(string name);

        [LibraryImport(ObjCLib, StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint sel_registerName(string name);

        [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
        private static partial nint objc_msgSend(nint receiver, nint selector);

        [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
        private static partial nint objc_msgSend_IntPtr(nint receiver, nint selector, nint arg1);

        [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
        private static partial byte objc_msgSend_IntPtr_OutIntPtr(nint receiver, nint selector, nint arg1, out nint error);

        [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
        private static partial byte objc_msgSend_Bool_OutIntPtr(nint receiver, nint selector, [MarshalAs(UnmanagedType.I1)] bool arg1, out nint error);
    }
}
#endif
