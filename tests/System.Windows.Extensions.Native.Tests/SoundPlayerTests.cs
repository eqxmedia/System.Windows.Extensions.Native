using System.ComponentModel;
using System.Media;
using System.Media.Internals;
using System.Runtime.Serialization;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

[Collection(AudioBackendTestCollection.Name)]
public sealed class SoundPlayerTests
{
    [Fact]
    public void BinaryCompatibility_MatchesDotNetSoundPlayer()
    {
        Type playerType = typeof(SoundPlayer);
        Assert.Equal("System.Media", playerType.Namespace);
        Assert.Equal(typeof(Component), playerType.BaseType);
        Assert.True(typeof(ISerializable).IsAssignableFrom(playerType));
    }

    [Fact]
    public void PropertiesEventsAndPlayback_WorkWithBackend()
    {
        var fakeBackend = new FakeAudioBackend();
        AudioBackendProvider.SetBackend(fakeBackend);
        try
        {
            WavAudioData sample = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
            using var ms = new MemoryStream(sample.RawWavBytes);
            using var player = new SoundPlayer();

            int locationChangedCount = 0;
            int streamChangedCount = 0;
            int loadCompletedCount = 0;

            player.SoundLocationChanged += (_, _) => locationChangedCount++;
            player.StreamChanged += (_, _) => streamChangedCount++;
            player.LoadCompleted += (_, e) =>
            {
                Assert.Null(e.Error);
                Assert.False(e.Cancelled);
                loadCompletedCount++;
            };

            Assert.Equal(10000, player.LoadTimeout);
            Assert.Throws<ArgumentOutOfRangeException>(() => player.LoadTimeout = -1);

            player.SoundLocation = "test.wav";
            Assert.Equal(1, locationChangedCount);

            player.Stream = ms;
            Assert.Equal(1, streamChangedCount);
            Assert.Equal(string.Empty, player.SoundLocation);
            Assert.False(player.IsLoadCompleted);

            player.Load();
            Assert.True(player.IsLoadCompleted);
            Assert.Equal(1, loadCompletedCount);

            player.Play();
            Assert.Equal(1, fakeBackend.PlayCalls);
            Assert.False(fakeBackend.LastLoop);

            player.PlayLooping();
            Assert.Equal(2, fakeBackend.PlayCalls);
            Assert.True(fakeBackend.LastLoop);
            Assert.Equal(1, fakeBackend.StopCalls);

            player.Stop();
            Assert.Equal(2, fakeBackend.StopCalls);

            player.PlaySync();
            Assert.Equal(1, fakeBackend.PlaySyncCalls);
        }
        finally
        {
            AudioBackendProvider.SetBackend(null);
        }
    }

    [Fact]
    public async Task LoadAsync_RaisesLoadCompleted()
    {
        WavAudioData sample = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Question);
        using var ms = new MemoryStream(sample.RawWavBytes);
        using var player = new SoundPlayer(ms);

        var tcs = new TaskCompletionSource<AsyncCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.LoadCompleted += (_, e) => tcs.TrySetResult(e);
        player.LoadAsync();

        AsyncCompletedEventArgs args = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(args.Error);
        Assert.False(args.Cancelled);
        Assert.True(player.IsLoadCompleted);
    }

    [Fact]
    public void RapidPlayAndStop_DoesNotRaceNativeHandles()
    {
        WavAudioData sample = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
        using var ms = new MemoryStream(sample.RawWavBytes);
        using var player = new SoundPlayer(ms);
        player.Load();

        for (int i = 0; i < 60; i++)
        {
            player.Play();
            if (i % 3 == 0)
            {
                Thread.Yield();
            }

            player.Stop();
        }

        Assert.True(player.IsLoadCompleted);
    }

    [Fact]
    public async Task ConcurrentMultithreadedOperations_AreThreadSafeAndLeakFree()
    {
        var fakeBackend = new FakeAudioBackend();
        AudioBackendProvider.SetBackend(fakeBackend);
        try
        {
            WavAudioData sample = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
            using var ms = new MemoryStream(sample.RawWavBytes);
            using var player = new SoundPlayer(ms);
            player.Load();

            Task[] workers = new Task[8];
            for (int w = 0; w < workers.Length; w++)
            {
                int workerId = w;
                workers[w] = Task.Run(() =>
                {
                    for (int i = 0; i < 80; i++)
                    {
                        switch ((workerId + i) % 7)
                        {
                            case 0:
                                player.Play();
                                break;
                            case 1:
                                player.PlayLooping();
                                break;
                            case 2:
                                player.Stop();
                                break;
                            case 3:
                                player.PlaySync();
                                break;
                            case 4:
                                player.Load();
                                break;
                            case 5:
                                player.LoadAsync();
                                break;
                            case 6:
                                player.LoadTimeout = 5000 + (i % 100);
                                player.Tag = i;
                                _ = player.IsLoadCompleted;
                                _ = player.LoadTimeout;
                                _ = player.Tag;
                                SystemSounds.Beep.Play();
                                break;
                        }
                    }
                });
            }

            await Task.WhenAll(workers);
            player.Dispose();

            // Every playback started during concurrent Play/PlayLooping must have been stopped without leaks.
            Assert.True(fakeBackend.PlayCalls > 0);
            Assert.Equal(fakeBackend.PlayCalls, fakeBackend.StopCalls);
        }
        finally
        {
            AudioBackendProvider.SetBackend(null);
        }
    }

    [Fact]
    public void FileLocationFileUriMissingFileAndNoSource_BehaveAsExpected()
    {
        var fakeBackend = new FakeAudioBackend();
        AudioBackendProvider.SetBackend(fakeBackend);
        string tempFile = Path.Combine(Path.GetTempPath(), $"soundplayer-test-{Guid.NewGuid():N}.wav");
        try
        {
            WavAudioData sample = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
            File.WriteAllBytes(tempFile, sample.RawWavBytes);

            // No source -> plays Beep
            using (var emptyPlayer = new SoundPlayer())
            {
                emptyPlayer.Play();
                Assert.Equal(SystemSoundKind.Beep, fakeBackend.LastSystemSound);
            }

            // Local file path constructor + lazy Play()
            using (var filePlayer = new SoundPlayer(tempFile))
            {
                Assert.Equal(tempFile, filePlayer.SoundLocation);
                filePlayer.SoundLocation = tempFile; // no-op when unchanged
                filePlayer.Play();
                Assert.True(filePlayer.IsLoadCompleted);
                Assert.Equal(1, fakeBackend.PlayCalls);
            }

            // file:// URI
            using (var uriPlayer = new SoundPlayer(new Uri(tempFile).AbsoluteUri))
            {
                uriPlayer.Load();
                Assert.True(uriPlayer.IsLoadCompleted);
            }

            // Missing file throws FileNotFoundException
            using (var missingPlayer = new SoundPlayer(tempFile + ".missing"))
            {
                Assert.Throws<FileNotFoundException>(() => missingPlayer.Load());
            }
        }
        finally
        {
            AudioBackendProvider.SetBackend(null);
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task LoadAsync_ErrorAndSynchronizationContext_ReportsAsyncCompletedArgs()
    {
        var syncCtx = new ImmediateSyncContext();
        SynchronizationContext? prev = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(syncCtx);
        try
        {
            using var player = new SoundPlayer(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.wav"));
            var tcs = new TaskCompletionSource<AsyncCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.LoadCompleted += (_, e) => tcs.TrySetResult(e);
            player.LoadAsync();

            AsyncCompletedEventArgs args = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsType<FileNotFoundException>(args.Error);
            Assert.False(args.Cancelled);
            Assert.True(syncCtx.PostCount > 0);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prev);
        }
    }

    [Fact]
    public void Serialization_RoundTripsSoundLocationStreamAndLoadTimeout()
    {
#pragma warning disable SYSLIB0050
        var info = new SerializationInfo(typeof(SoundPlayer), new FormatterConverter());
        var context = new StreamingContext(StreamingContextStates.All);
        using var ms = new MemoryStream([1, 2, 3]);
        using var original = new SoundPlayer
        {
            SoundLocation = "beep.wav",
            LoadTimeout = 4321,
            Tag = "meta",
        };
        ((ISerializable)original).GetObjectData(info, context);

        var restored = new TestableSoundPlayer(info, context);
        Assert.Equal("beep.wav", restored.SoundLocation);
        Assert.Equal(4321, restored.LoadTimeout);
        restored.Dispose();

        var streamInfo = new SerializationInfo(typeof(SoundPlayer), new FormatterConverter());
        using var streamPlayer = new SoundPlayer(ms) { LoadTimeout = 2500 };
        ((ISerializable)streamPlayer).GetObjectData(streamInfo, context);
        using var restoredStream = new TestableSoundPlayer(streamInfo, context);
        Assert.Same(ms, restoredStream.Stream);
        Assert.Equal(2500, restoredStream.LoadTimeout);
#pragma warning restore SYSLIB0050
    }

    private sealed class TestableSoundPlayer(SerializationInfo info, StreamingContext context)
        : SoundPlayer(info, context)
    {
    }

    private sealed class ImmediateSyncContext : SynchronizationContext
    {
        private int _postCount;

        public int PostCount => Volatile.Read(ref _postCount);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _postCount);
            d(state);
        }
    }
}
