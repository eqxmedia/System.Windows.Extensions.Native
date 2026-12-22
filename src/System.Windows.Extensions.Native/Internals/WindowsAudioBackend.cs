#if !BROWSER
using System.Runtime.InteropServices;

namespace System.Media.Internals;

internal sealed unsafe class WindowsAudioBackend : IAudioBackend
{
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;
    private const uint WhdrBeginLoop = 0x00000004;
    private const uint WhdrEndLoop = 0x00000008;

    private const uint MbOk = 0x00000000;
    private const uint MbIconHand = 0x00000010;
    private const uint MbIconQuestion = 0x00000020;
    private const uint MbIconExclamation = 0x00000030;
    private const uint MbIconAsterisk = 0x00000040;

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        var playback = new WindowsWaveOutPlayback(wav, loop);
        playback.StartAsync();
        return playback;
    }

    public void PlaySync(WavAudioData wav)
    {
        using var playback = new WindowsWaveOutPlayback(wav, loop: false);
        playback.RunBlocking();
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

    private sealed class WindowsWaveOutPlayback : IAudioPlayback
    {
        private static ulong s_threadSeq;

        private readonly WavAudioData _wav;
        private readonly bool _loop;
        private readonly object _sync = new();
        private nint _doneEvent;
        private volatile bool _stopped;
        private int _disposed;

        public WindowsWaveOutPlayback(WavAudioData wav, bool loop)
        {
            _wav = wav;
            _loop = loop;
        }

        public void StartAsync()
        {
            ulong seq = Interlocked.Increment(ref s_threadSeq);
            var thread = new Thread(RunBlocking)
            {
                Name = $"EQXMedia.System.Windows.Extensions.Native.WinMM#{seq}",
                IsBackground = true,
            };
            thread.Start();
        }

        public void RunBlocking()
        {
            if (_stopped || _wav.DataLength <= 0)
            {
                return;
            }

            nint evt = CreateEventW(0, bManualReset: false, bInitialState: false, null);
            if (evt == 0)
            {
                return;
            }

            lock (_sync)
            {
                if (_stopped)
                {
                    CloseHandle(evt);
                    return;
                }

                _doneEvent = evt;
            }

            var format = new WaveFormatEx
            {
                FormatTag = _wav.AudioFormat,
                Channels = _wav.Channels,
                SamplesPerSec = (uint)_wav.SampleRate,
                AvgBytesPerSec = (uint)_wav.ByteRate,
                BlockAlign = _wav.BlockAlign,
                BitsPerSample = _wav.BitsPerSample,
                ExtraSize = 0,
            };

            nint hWaveOut = 0;
            uint openResult = waveOutOpen(out hWaveOut, WaveMapper, ref format, evt, 0, CallbackEvent);
            if (openResult != 0 || hWaveOut == 0)
            {
                CleanupEvent(evt);
                return;
            }

            if (_stopped)
            {
                waveOutClose(hWaveOut);
                CleanupEvent(evt);
                return;
            }

            GCHandle pcmPin = GCHandle.Alloc(_wav.RawWavBytes, GCHandleType.Pinned);
            try
            {
                nint dataPtr = pcmPin.AddrOfPinnedObject() + _wav.DataOffset;
                var header = new WaveHdr
                {
                    Data = dataPtr,
                    BufferLength = (uint)_wav.DataLength,
                    Flags = _loop ? (WhdrBeginLoop | WhdrEndLoop) : 0,
                    Loops = _loop ? uint.MaxValue : 0,
                };

                uint hdrSize = (uint)sizeof(WaveHdr);
                if (waveOutPrepareHeader(hWaveOut, &header, hdrSize) == 0)
                {
                    try
                    {
                        if (!_stopped && waveOutWrite(hWaveOut, &header, hdrSize) == 0)
                        {
                            while (!_stopped && (Volatile.Read(ref header.Flags) & WhdrDone) == 0)
                            {
                                WaitForSingleObject(evt, 100);
                            }
                        }
                    }
                    finally
                    {
                        waveOutReset(hWaveOut);
                        waveOutUnprepareHeader(hWaveOut, &header, hdrSize);
                    }
                }
            }
            finally
            {
                pcmPin.Free();
                waveOutClose(hWaveOut);
                CleanupEvent(evt);
            }
        }

        public void Stop()
        {
            _stopped = true;
            lock (_sync)
            {
                if (_doneEvent != 0)
                {
                    SetEvent(_doneEvent);
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Stop();
        }

        private void CleanupEvent(nint evt)
        {
            lock (_sync)
            {
                if (_doneEvent == evt)
                {
                    _doneEvent = 0;
                }

                CloseHandle(evt);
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
    private static extern bool SetEvent(nint handle);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
#endif
