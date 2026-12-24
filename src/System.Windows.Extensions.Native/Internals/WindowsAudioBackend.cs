#if !BROWSER
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace System.Media.Internals;

[SuppressMessage("Security", "S6640:Make sure that using \"unsafe\" is safe here.", Justification = "Direct native C-ABI audio interop requires unmanaged pointers for zero-reflection NativeAOT compatibility.")]
internal sealed unsafe partial class WindowsAudioBackend : IAudioBackend
{
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;
    private const int BufferCount = 3;

    private const uint MbOk = 0x00000000;
    private const uint MbIconHand = 0x00000010;
    private const uint MbIconQuestion = 0x00000020;
    private const uint MbIconExclamation = 0x00000030;
    private const uint MbIconAsterisk = 0x00000040;

    private static readonly WinMmApi s_defaultApi = new();
    private static ulong s_threadSeq;

    private readonly WinMmApi _api;
    private readonly AudioMixer _mixer = new();
#if NET9_0_OR_GREATER
    private readonly Lock _streamLock = new();
#else
    private readonly object _streamLock = new();
#endif

    public WindowsAudioBackend()
        : this(s_defaultApi)
    {
    }

    internal WindowsAudioBackend(WinMmApi api)
    {
        _api = api;
    }

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        if (!AudioMixerVoice.IsSupportedWav(wav))
        {
            return NullAudioPlayback.Instance;
        }

        var voice = new AudioMixerVoice(wav, loop);
        EnqueueVoice(voice);
        return voice;
    }

    public void PlaySync(WavAudioData wav)
    {
        if (!AudioMixerVoice.IsSupportedWav(wav))
        {
            return;
        }

        using var voice = new AudioMixerVoice(wav, loop: false);
        EnqueueVoice(voice);
        voice.Wait();
    }

    public void PlaySystemSound(SystemSoundKind kind)
    {
        uint flags = kind switch
        {
            SystemSoundKind.Asterisk => MbIconAsterisk,
            SystemSoundKind.Exclamation => MbIconExclamation,
            SystemSoundKind.Hand => MbIconHand,
            SystemSoundKind.Question => MbIconQuestion,
            _ => MbOk,
        };

        _api.MessageBeep(flags);
    }

    private void EnqueueVoice(AudioMixerVoice voice)
    {
        if (_mixer.Enqueue(voice))
        {
            ulong seq = Interlocked.Increment(ref s_threadSeq);
            var thread = new Thread(RunMixerLoop)
            {
                Name = $"EQXMedia.System.Windows.Extensions.Native.WinMM#{seq}",
                IsBackground = true,
            };
            thread.Start();
        }
    }

    private void RunMixerLoop()
    {
        lock (_streamLock)
        {
            nint evt = _api.CreateEvent(0, false, false, null);
            if (evt == 0)
            {
                _mixer.FailAllVoices();
                return;
            }

            const ushort BitsPerSample = 16;
            const ushort BlockAlign = AudioMixer.Channels * (BitsPerSample / 8);

            var format = new WaveFormatEx
            {
                FormatTag = 1, // WAVE_FORMAT_PCM
                Channels = AudioMixer.Channels,
                SamplesPerSec = AudioMixer.SampleRate,
                AvgBytesPerSec = AudioMixer.SampleRate * BlockAlign,
                BlockAlign = BlockAlign,
                BitsPerSample = BitsPerSample,
                ExtraSize = 0,
            };

            uint openResult = _api.WaveOutOpen(out nint hWaveOut, WaveMapper, ref format, evt, 0, CallbackEvent);
            if (openResult != 0 || hWaveOut == 0)
            {
                _api.CloseHandle(evt);
                _mixer.FailAllVoices();
                return;
            }

            bool anyStoppedByCaller = false;
            bool wroteAny = false;
            bool writeFailed = false;

            var mixBuffer = new float[AudioMixer.ChunkSamples];
            var pcmBuffers = new short[BufferCount][];
            var pins = new GCHandle[BufferCount];
            var prepared = new bool[BufferCount];
            var inFlight = new bool[BufferCount];
            WaveHdr* headers = (WaveHdr*)NativeMemory.AllocZeroed(BufferCount, (nuint)sizeof(WaveHdr));
            uint hdrSize = (uint)sizeof(WaveHdr);
            uint bufferBytes = (uint)(AudioMixer.ChunkSamples * sizeof(short));

            try
            {
                if (!PrepareHeaders(hWaveOut, pcmBuffers, pins, headers, prepared, hdrSize, bufferBytes))
                {
                    writeFailed = true;
                    return;
                }

                while (true)
                {
                    int slot = WaitForAvailableSlot(evt, headers, inFlight);

                    bool hasChunk = _mixer.MixNextChunk(mixBuffer, AudioMixer.ChunkFrames, out bool stoppedInChunk);
                    anyStoppedByCaller |= stoppedInChunk;
                    if (!hasChunk)
                    {
                        break;
                    }

                    AudioMixer.ConvertFloatToInt16(mixBuffer, pcmBuffers[slot]);

                    if (_api.WaveOutWrite(hWaveOut, &headers[slot], hdrSize) != 0)
                    {
                        writeFailed = true;
                        break;
                    }

                    inFlight[slot] = true;
                    wroteAny = true;
                    _mixer.FinishChunk();
                }

                if (!writeFailed)
                {
                    if (anyStoppedByCaller)
                    {
                        _api.WaveOutReset(hWaveOut);
                    }
                    else if (wroteAny)
                    {
                        DrainPendingBuffers(evt, headers, inFlight);
                    }
                }
            }
            finally
            {
                CleanupWaveOut(hWaveOut, evt, headers, prepared, pins, hdrSize, writeFailed);
            }
        }
    }

    private bool PrepareHeaders(
        nint hWaveOut,
        short[][] pcmBuffers,
        GCHandle[] pins,
        WaveHdr* headers,
        bool[] prepared,
        uint hdrSize,
        uint bufferBytes)
    {
        for (int i = 0; i < BufferCount; i++)
        {
            pcmBuffers[i] = new short[AudioMixer.ChunkSamples];
            pins[i] = GCHandle.Alloc(pcmBuffers[i], GCHandleType.Pinned);
            headers[i].Data = pins[i].AddrOfPinnedObject();
            headers[i].BufferLength = bufferBytes;

            if (_api.WaveOutPrepareHeader(hWaveOut, &headers[i], hdrSize) != 0)
            {
                return false;
            }

            prepared[i] = true;
        }

        return true;
    }

    private int WaitForAvailableSlot(nint evt, WaveHdr* headers, bool[] inFlight)
    {
        while (true)
        {
            for (int i = 0; i < BufferCount; i++)
            {
                if (!inFlight[i] || (Volatile.Read(ref headers[i].Flags) & WhdrDone) != 0)
                {
                    inFlight[i] = false;
                    return i;
                }
            }

            _api.WaitForSingleObject(evt, 25);
        }
    }

    private void DrainPendingBuffers(nint evt, WaveHdr* headers, bool[] inFlight)
    {
        while (HasPendingBuffer(headers, inFlight))
        {
            _api.WaitForSingleObject(evt, 50);
        }
    }

    private static bool HasPendingBuffer(WaveHdr* headers, bool[] inFlight)
    {
        for (int i = 0; i < BufferCount; i++)
        {
            if (inFlight[i] && (Volatile.Read(ref headers[i].Flags) & WhdrDone) == 0)
            {
                return true;
            }
        }

        return false;
    }

    private void CleanupWaveOut(
        nint hWaveOut,
        nint evt,
        WaveHdr* headers,
        bool[] prepared,
        GCHandle[] pins,
        uint hdrSize,
        bool writeFailed)
    {
        _api.WaveOutReset(hWaveOut);

        for (int i = 0; i < BufferCount; i++)
        {
            if (prepared[i])
            {
                _api.WaveOutUnprepareHeader(hWaveOut, &headers[i], hdrSize);
            }
        }

        NativeMemory.Free(headers);

        for (int i = 0; i < BufferCount; i++)
        {
            if (pins[i].IsAllocated)
            {
                pins[i].Free();
            }
        }

        _api.WaveOutClose(hWaveOut);
        _api.CloseHandle(evt);
        _mixer.CompleteDeferred();

        if (writeFailed)
        {
            _mixer.FailAllVoices();
        }
    }

    internal delegate uint WaveOutOpenDelegate(out nint hWaveOut, uint deviceId, ref WaveFormatEx format, nint callback, nint instance, uint flags);
    internal delegate uint WaveOutHeaderDelegate(nint hWaveOut, WaveHdr* header, uint size);
    internal delegate nint CreateEventDelegate(nint securityAttributes, bool bManualReset, bool bInitialState, string? name);

    internal sealed partial class WinMmApi
    {
        public WaveOutOpenDelegate WaveOutOpen { get; init; } = waveOutOpen;
        public WaveOutHeaderDelegate WaveOutPrepareHeader { get; init; } = waveOutPrepareHeader;
        public WaveOutHeaderDelegate WaveOutWrite { get; init; } = waveOutWrite;
        public WaveOutHeaderDelegate WaveOutUnprepareHeader { get; init; } = waveOutUnprepareHeader;
        public Func<nint, uint> WaveOutReset { get; init; } = waveOutReset;
        public Func<nint, uint> WaveOutClose { get; init; } = waveOutClose;
        public Func<uint, bool> MessageBeep { get; init; } = MessageBeepNative;
        public CreateEventDelegate CreateEvent { get; init; } = CreateEventW;
        public Func<nint, uint, uint> WaitForSingleObject { get; init; } = WaitForSingleObjectNative;
        public Func<nint, bool> CloseHandle { get; init; } = CloseHandleNative;

        [LibraryImport("winmm.dll")]
        private static partial uint waveOutOpen(out nint hWaveOut, uint deviceId, ref WaveFormatEx format, nint callback, nint instance, uint flags);

        [LibraryImport("winmm.dll")]
        private static partial uint waveOutPrepareHeader(nint hWaveOut, WaveHdr* header, uint size);

        [LibraryImport("winmm.dll")]
        private static partial uint waveOutWrite(nint hWaveOut, WaveHdr* header, uint size);

        [LibraryImport("winmm.dll")]
        private static partial uint waveOutUnprepareHeader(nint hWaveOut, WaveHdr* header, uint size);

        [LibraryImport("winmm.dll")]
        private static partial uint waveOutReset(nint hWaveOut);

        [LibraryImport("winmm.dll")]
        private static partial uint waveOutClose(nint hWaveOut);

        [LibraryImport("user32.dll", EntryPoint = "MessageBeep")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool MessageBeepNative(uint type);

        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint CreateEventW(nint securityAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? name);

        [LibraryImport("kernel32.dll", EntryPoint = "WaitForSingleObject")]
        private static partial uint WaitForSingleObjectNative(nint handle, uint milliseconds);

        [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CloseHandleNative(nint handle);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WaveHdr
    {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }
}
#endif
