#if !BROWSER
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace System.Media.Internals;

[SuppressMessage("Security", "S6640:Make sure that using \"unsafe\" is safe here.", Justification = "Direct native C-ABI audio interop requires unmanaged pointers for zero-reflection NativeAOT compatibility.")]
internal sealed unsafe class WindowsAudioBackend : IAudioBackend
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

    private static ulong s_threadSeq;

    private readonly AudioMixer _mixer = new();
    private readonly object _streamLock = new();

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

        MessageBeep(flags);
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
            nint evt = CreateEventW(0, bManualReset: false, bInitialState: false, null);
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

            uint openResult = waveOutOpen(out nint hWaveOut, WaveMapper, ref format, evt, 0, CallbackEvent);
            if (openResult != 0 || hWaveOut == 0)
            {
                CloseHandle(evt);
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
                for (int i = 0; i < BufferCount; i++)
                {
                    pcmBuffers[i] = new short[AudioMixer.ChunkSamples];
                    pins[i] = GCHandle.Alloc(pcmBuffers[i], GCHandleType.Pinned);
                    headers[i].Data = pins[i].AddrOfPinnedObject();
                    headers[i].BufferLength = bufferBytes;

                    if (waveOutPrepareHeader(hWaveOut, &headers[i], hdrSize) != 0)
                    {
                        writeFailed = true;
                        return;
                    }

                    prepared[i] = true;
                }

                while (true)
                {
                    int slot = -1;
                    while (slot < 0)
                    {
                        for (int i = 0; i < BufferCount; i++)
                        {
                            if (!inFlight[i] || (Volatile.Read(ref headers[i].Flags) & WhdrDone) != 0)
                            {
                                inFlight[i] = false;
                                slot = i;
                                break;
                            }
                        }

                        if (slot < 0)
                        {
                            WaitForSingleObject(evt, 25);
                        }
                    }

                    bool hasChunk = _mixer.MixNextChunk(mixBuffer, AudioMixer.ChunkFrames, out bool stoppedInChunk);
                    anyStoppedByCaller |= stoppedInChunk;
                    if (!hasChunk)
                    {
                        break;
                    }

                    AudioMixer.ConvertFloatToInt16(mixBuffer, pcmBuffers[slot]);

                    if (waveOutWrite(hWaveOut, &headers[slot], hdrSize) != 0)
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
                        waveOutReset(hWaveOut);
                    }
                    else if (wroteAny)
                    {
                        while (true)
                        {
                            bool anyPending = false;
                            for (int i = 0; i < BufferCount; i++)
                            {
                                if (inFlight[i] && (Volatile.Read(ref headers[i].Flags) & WhdrDone) == 0)
                                {
                                    anyPending = true;
                                    break;
                                }
                            }

                            if (!anyPending)
                            {
                                break;
                            }

                            WaitForSingleObject(evt, 50);
                        }
                    }
                }
            }
            finally
            {
                waveOutReset(hWaveOut);

                for (int i = 0; i < BufferCount; i++)
                {
                    if (prepared[i])
                    {
                        waveOutUnprepareHeader(hWaveOut, &headers[i], hdrSize);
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

                waveOutClose(hWaveOut);
                CloseHandle(evt);
                _mixer.CompleteDeferred();

                if (writeFailed)
                {
                    _mixer.FailAllVoices();
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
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
    private struct WaveHdr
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

    [DllImport("winmm.dll")]
    private static extern uint waveOutOpen(out nint hWaveOut, uint deviceId, ref WaveFormatEx format, nint callback, nint instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern uint waveOutPrepareHeader(nint hWaveOut, WaveHdr* header, uint size);

    [DllImport("winmm.dll")]
    private static extern uint waveOutWrite(nint hWaveOut, WaveHdr* header, uint size);

    [DllImport("winmm.dll")]
    private static extern uint waveOutUnprepareHeader(nint hWaveOut, WaveHdr* header, uint size);

    [DllImport("winmm.dll")]
    private static extern uint waveOutReset(nint hWaveOut);

    [DllImport("winmm.dll")]
    private static extern uint waveOutClose(nint hWaveOut);

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateEventW(nint securityAttributes, bool bManualReset, bool bInitialState, string? name);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
#endif
