using System.Collections.Concurrent;
using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed unsafe class WindowsAudioBackendTests
{
    private const uint WhdrDone = 0x00000001;

    [Fact]
    public void PlaySyncPlayLoopingAndSystemSounds_WorkWithInjectedWinMmApi()
    {
        var recordedBeeps = new ConcurrentBag<uint>();
        int writes = 0;
        int resets = 0;
        int closes = 0;
        int unprepares = 0;
        int closedHandles = 0;

        var api = new WindowsAudioBackend.WinMmApi
        {
            CreateEvent = (_, _, _, _) => 0x1001,
            WaveOutOpen = (out nint handle, uint _, ref WindowsAudioBackend.WaveFormatEx _, nint _, nint _, uint _) =>
            {
                handle = 0x2001;
                return 0;
            },
            WaveOutPrepareHeader = (_, _, _) => 0,
            WaveOutWrite = (_, header, _) =>
            {
                Interlocked.Increment(ref writes);
                Volatile.Write(ref header->Flags, WhdrDone);
                return 0;
            },
            WaveOutUnprepareHeader = (_, _, _) =>
            {
                Interlocked.Increment(ref unprepares);
                return 0;
            },
            WaveOutReset = _ =>
            {
                Interlocked.Increment(ref resets);
                return 0;
            },
            WaveOutClose = _ =>
            {
                Interlocked.Increment(ref closes);
                return 0;
            },
            WaitForSingleObject = (_, _) => 0,
            CloseHandle = _ =>
            {
                Interlocked.Increment(ref closedHandles);
                return true;
            },
            MessageBeep = flags =>
            {
                recordedBeeps.Add(flags);
                return true;
            },
        };

        var backend = new WindowsAudioBackend(api);
        WavAudioData shortWav = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 256);

        backend.PlaySync(shortWav);
        Assert.True(writes > 0);
        Assert.Equal(3, unprepares);
        Assert.True(resets >= 1);
        Assert.Equal(1, closes);
        Assert.Equal(1, closedHandles);

        // Unsupported / empty WAV returns NullAudioPlayback and no-ops PlaySync
        WavAudioData emptyWav = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 0);
        Assert.Same(NullAudioPlayback.Instance, backend.Play(emptyWav, loop: false));
        backend.PlaySync(emptyWav);

        // All 5 SystemSoundKind values dispatch MessageBeep
        foreach (SystemSoundKind kind in Enum.GetValues<SystemSoundKind>())
        {
            backend.PlaySystemSound(kind);
        }

        Assert.Equal(5, recordedBeeps.Count);
        Assert.Contains(0x00000000u, recordedBeeps);
        Assert.Contains(0x00000010u, recordedBeeps);
        Assert.Contains(0x00000020u, recordedBeeps);
        Assert.Contains(0x00000030u, recordedBeeps);
        Assert.Contains(0x00000040u, recordedBeeps);
    }

    [Fact]
    public void PlayLooping_StopAndWaitForPendingBuffers_ExercisesWaitAndResetPaths()
    {
        int waitCalls = 0;
        int resets = 0;
        using var wroteFirst = new ManualResetEventSlim(false);
        var pendingHeaders = new ConcurrentQueue<nint>();

        var api = new WindowsAudioBackend.WinMmApi
        {
            CreateEvent = (_, _, _, _) => 0x1002,
            WaveOutOpen = (out nint handle, uint _, ref WindowsAudioBackend.WaveFormatEx _, nint _, nint _, uint _) =>
            {
                handle = 0x2002;
                return 0;
            },
            WaveOutPrepareHeader = (_, _, _) => 0,
            WaveOutWrite = (_, header, _) =>
            {
                // Leave Flags = 0 so WaitForSingleObject is triggered when all 3 slots fill or drain
                Volatile.Write(ref header->Flags, 0);
                pendingHeaders.Enqueue((nint)header);
                wroteFirst.Set();
                return 0;
            },
            WaveOutUnprepareHeader = (_, _, _) => 0,
            WaveOutReset = _ =>
            {
                Interlocked.Increment(ref resets);
                while (pendingHeaders.TryDequeue(out nint ptr))
                {
                    Volatile.Write(ref ((WindowsAudioBackend.WaveHdr*)ptr)->Flags, WhdrDone);
                }

                return 0;
            },
            WaveOutClose = _ => 0,
            WaitForSingleObject = (_, _) =>
            {
                Interlocked.Increment(ref waitCalls);
                if (pendingHeaders.TryDequeue(out nint ptr))
                {
                    Volatile.Write(ref ((WindowsAudioBackend.WaveHdr*)ptr)->Flags, WhdrDone);
                }

                return 0;
            },
            CloseHandle = _ => true,
            MessageBeep = _ => true,
        };

        var backend = new WindowsAudioBackend(api);
        WavAudioData longWav = AlsaAudioBackendTests.CreateTestWav(1, 2, 48000, 16, frames: AudioMixer.ChunkFrames * 5);

        // 1) PlaySync drains pending buffers via WaitForSingleObject
        backend.PlaySync(longWav);
        Assert.True(waitCalls > 0);

        // 2) Looping playback stopped by caller exercises anyStoppedByCaller -> waveOutReset
        wroteFirst.Reset();
        using IAudioPlayback looping = backend.Play(longWav, loop: true);
        Assert.True(wroteFirst.Wait(TimeSpan.FromSeconds(5)));
        looping.Stop();
        looping.Dispose();
        looping.Dispose();
        Assert.True(resets >= 1);
    }

    [Fact]
    public void FailurePaths_CreateEventOpenPrepareAndWrite_CompleteGracefully()
    {
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 256);

        // CreateEvent returns 0
        var createEventFail = new WindowsAudioBackend(new WindowsAudioBackend.WinMmApi
        {
            CreateEvent = (_, _, _, _) => 0,
        });
        createEventFail.PlaySync(wav);

        // waveOutOpen fails
        int closedHandle = 0;
        var openFail = new WindowsAudioBackend(new WindowsAudioBackend.WinMmApi
        {
            CreateEvent = (_, _, _, _) => 0x1003,
            WaveOutOpen = (out nint handle, uint _, ref WindowsAudioBackend.WaveFormatEx _, nint _, nint _, uint _) =>
            {
                handle = 0;
                return 1;
            },
            CloseHandle = _ =>
            {
                Interlocked.Increment(ref closedHandle);
                return true;
            },
        });
        openFail.PlaySync(wav);
        Assert.Equal(1, closedHandle);

        // waveOutPrepareHeader fails on second buffer
        int prepareCount = 0;
        int unprepareCount = 0;
        var prepareFail = new WindowsAudioBackend(new WindowsAudioBackend.WinMmApi
        {
            CreateEvent = (_, _, _, _) => 0x1004,
            WaveOutOpen = (out nint handle, uint _, ref WindowsAudioBackend.WaveFormatEx _, nint _, nint _, uint _) =>
            {
                handle = 0x2004;
                return 0;
            },
            WaveOutPrepareHeader = (_, _, _) => Interlocked.Increment(ref prepareCount) == 2 ? 1u : 0u,
            WaveOutUnprepareHeader = (_, _, _) =>
            {
                Interlocked.Increment(ref unprepareCount);
                return 0;
            },
            WaveOutReset = _ => 0,
            WaveOutClose = _ => 0,
            CloseHandle = _ => true,
        });
        prepareFail.PlaySync(wav);
        Assert.Equal(1, unprepareCount);

        // waveOutWrite fails
        int writeAttempts = 0;
        var writeFail = new WindowsAudioBackend(new WindowsAudioBackend.WinMmApi
        {
            CreateEvent = (_, _, _, _) => 0x1005,
            WaveOutOpen = (out nint handle, uint _, ref WindowsAudioBackend.WaveFormatEx _, nint _, nint _, uint _) =>
            {
                handle = 0x2005;
                return 0;
            },
            WaveOutPrepareHeader = (_, _, _) => 0,
            WaveOutWrite = (_, _, _) =>
            {
                Interlocked.Increment(ref writeAttempts);
                return 1;
            },
            WaveOutUnprepareHeader = (_, _, _) => 0,
            WaveOutReset = _ => 0,
            WaveOutClose = _ => 0,
            CloseHandle = _ => true,
        });
        writeFail.PlaySync(wav);
        Assert.Equal(1, writeAttempts);
    }

    [Fact]
    public void LiveWindowsSmokeTest_PlaysWhenRunningOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var backend = new WindowsAudioBackend();
        WavAudioData shortSilent = AlsaAudioBackendTests.CreateTestWav(1, 1, 22050, 16, frames: 256);

        backend.PlaySync(shortSilent);

        using IAudioPlayback playback = backend.Play(shortSilent, loop: false);
        Assert.NotNull(playback);
        playback.Stop();
    }
}
