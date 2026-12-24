using System.ComponentModel;
using System.Media.Internals;
using System.Runtime.Serialization;

namespace System.Media;

/// <summary>
/// Controls playback of a sound from a .wav file or stream.
/// </summary>
[Serializable]
[ToolboxItem(false)]
public class SoundPlayer : Component, ISerializable
{
    private const int DefaultLoadTimeout = 10000;

#if NET9_0_OR_GREATER
    private readonly Lock _sync = new();
    private readonly Lock _loadSync = new();
#else
    private readonly object _sync = new();
    private readonly object _loadSync = new();
#endif
    private string _soundLocation = string.Empty;
    private Stream? _stream;
    private object? _tag;
    private int _loadTimeout = DefaultLoadTimeout;
    private bool _isLoadCompleted;
    private volatile bool _disposed;
    private WavAudioData? _loadedAudio;
    private IAudioPlayback? _activePlayback;
    private CancellationTokenSource? _loadCts;

    /// <summary>
    /// Initializes a new instance of the <see cref="SoundPlayer"/> class.
    /// </summary>
    public SoundPlayer()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SoundPlayer"/> class and attaches the specified .wav file.
    /// </summary>
    /// <param name="soundLocation">The location of a .wav file to load.</param>
    public SoundPlayer(string soundLocation)
        : this()
    {
        SoundLocation = soundLocation;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SoundPlayer"/> class and attaches the .wav file within the specified <see cref="System.IO.Stream"/>.
    /// </summary>
    /// <param name="stream">A <see cref="System.IO.Stream"/> to a .wav file.</param>
    public SoundPlayer(Stream? stream)
        : this()
    {
        Stream = stream;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SoundPlayer"/> class from serialized data.
    /// </summary>
    /// <param name="serializationInfo">The <see cref="SerializationInfo"/> to be used for deserialization.</param>
    /// <param name="context">The destination to be used for deserialization.</param>
    protected SoundPlayer(SerializationInfo serializationInfo, StreamingContext context)
        : this()
    {
        ArgumentNullException.ThrowIfNull(serializationInfo);

        foreach (SerializationEntry entry in serializationInfo)
        {
            switch (entry.Name)
            {
                case nameof(SoundLocation):
                    SoundLocation = (string?)entry.Value ?? string.Empty;
                    break;
                case nameof(Stream):
                    Stream = entry.Value as Stream;
                    break;
                case nameof(LoadTimeout):
                    LoadTimeout = Convert.ToInt32(entry.Value);
                    break;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether loading of a .wav file has successfully completed.
    /// </summary>
    public bool IsLoadCompleted
    {
        get
        {
            lock (_sync)
            {
                return _isLoadCompleted;
            }
        }
    }

    /// <summary>
    /// Gets or sets the time, in milliseconds, in which the .wav file must load.
    /// </summary>
    public int LoadTimeout
    {
        get => Volatile.Read(ref _loadTimeout);
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "LoadTimeout must be non-negative.");
            }

            Volatile.Write(ref _loadTimeout, value);
        }
    }

    /// <summary>
    /// Gets or sets the file path or URL of the .wav file to load.
    /// </summary>
    public string SoundLocation
    {
        get
        {
            lock (_sync)
            {
                return _soundLocation;
            }
        }
        set
        {
            string normalized = value ?? string.Empty;
            bool changed = false;
            lock (_sync)
            {
                if (!string.Equals(_soundLocation, normalized, StringComparison.Ordinal))
                {
                    _soundLocation = normalized;
                    _stream = null;
                    _loadedAudio = null;
                    _isLoadCompleted = false;
                    changed = true;
                }
            }

            if (!changed)
            {
                return;
            }

            Stop();
            OnSoundLocationChanged(EventArgs.Empty);
        }
    }

    /// <summary>
    /// Gets or sets the <see cref="System.IO.Stream"/> from which to load the .wav file.
    /// </summary>
    public Stream? Stream
    {
        get
        {
            lock (_sync)
            {
                return _stream;
            }
        }
        set
        {
            bool changed = false;
            lock (_sync)
            {
                if (!ReferenceEquals(_stream, value))
                {
                    _stream = value;
                    _soundLocation = string.Empty;
                    _loadedAudio = null;
                    _isLoadCompleted = false;
                    changed = true;
                }
            }

            if (!changed)
            {
                return;
            }

            Stop();
            OnStreamChanged(EventArgs.Empty);
        }
    }

    /// <summary>
    /// Gets or sets the <see cref="object"/> that contains data about the <see cref="SoundPlayer"/>.
    /// </summary>
    public object? Tag
    {
        get => Volatile.Read(ref _tag);
        set => Volatile.Write(ref _tag, value);
    }

    /// <summary>
    /// Occurs when a .wav file has been successfully or unsuccessfully loaded.
    /// </summary>
    public event AsyncCompletedEventHandler? LoadCompleted;

    /// <summary>
    /// Occurs when a new audio source path for this <see cref="SoundPlayer"/> has been set.
    /// </summary>
    public event EventHandler? SoundLocationChanged;

    /// <summary>
    /// Occurs when a new <see cref="System.IO.Stream"/> audio source for this <see cref="SoundPlayer"/> has been set.
    /// </summary>
    public event EventHandler? StreamChanged;

    /// <summary>
    /// Loads a sound synchronously.
    /// </summary>
    public void Load()
    {
        CancelPendingLoad();
        WavAudioData? audio = LoadAudioDataCore(CancellationToken.None);
        lock (_sync)
        {
            _loadedAudio = audio;
            _isLoadCompleted = true;
        }

        OnLoadCompleted(new AsyncCompletedEventArgs(error: null, cancelled: false, userState: null));
    }

    /// <summary>
    /// Loads a .wav file from a stream or a Web resource using a new thread.
    /// </summary>
    public void LoadAsync()
    {
        CancelPendingLoad();
        if (_disposed)
        {
            return;
        }

        int timeout = Volatile.Read(ref _loadTimeout);
        var cts = new CancellationTokenSource();
        if (timeout > 0)
        {
            cts.CancelAfter(timeout);
        }

        lock (_sync)
        {
            if (_disposed)
            {
                cts.Dispose();
                return;
            }

            _loadCts = cts;
        }

        SynchronizationContext? syncContext = SynchronizationContext.Current;
        _ = Task.Run(() => LoadAsyncWorker(cts, syncContext), CancellationToken.None);
    }

    private void LoadAsyncWorker(CancellationTokenSource cts, SynchronizationContext? syncContext)
    {
        Exception? error = null;
        bool cancelled = false;
        WavAudioData? audio = null;

        try
        {
            audio = LoadAudioDataCore(cts.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_loadCts, cts))
                {
                    _loadCts = null;
                    if (!cancelled && error is null && !_disposed)
                    {
                        _loadedAudio = audio;
                        _isLoadCompleted = true;
                    }
                }
            }

            cts.Dispose();
        }

        var args = new AsyncCompletedEventArgs(error, cancelled, userState: null);
        if (syncContext is not null)
        {
            syncContext.Post(static state =>
            {
                var (player, e) = ((SoundPlayer, AsyncCompletedEventArgs))state!;
                player.OnLoadCompleted(e);
            }, (this, args));
        }
        else
        {
            OnLoadCompleted(args);
        }
    }

    /// <summary>
    /// Plays the .wav file using a new thread, and loads the .wav file first if it has not been loaded.
    /// </summary>
    public void Play()
    {
        PlayInternal(loop: false, sync: false);
    }

    /// <summary>
    /// Plays and loops the .wav file using a new thread, and loads the .wav file first if it has not been loaded.
    /// </summary>
    public void PlayLooping()
    {
        PlayInternal(loop: true, sync: false);
    }

    /// <summary>
    /// Plays the .wav file and loads the .wav file first if it has not been loaded.
    /// </summary>
    public void PlaySync()
    {
        PlayInternal(loop: false, sync: true);
    }

    /// <summary>
    /// Stops playback of the sound if playback is occurring.
    /// </summary>
    public void Stop()
    {
        IAudioPlayback? playback;
        lock (_sync)
        {
            playback = _activePlayback;
            _activePlayback = null;
        }

        if (playback is not null)
        {
            playback.Stop();
            playback.Dispose();
        }
    }

    /// <summary>
    /// Raises the <see cref="LoadCompleted"/> event.
    /// </summary>
    /// <param name="e">An <see cref="AsyncCompletedEventArgs"/> that contains the event data.</param>
    protected virtual void OnLoadCompleted(AsyncCompletedEventArgs e) => LoadCompleted?.Invoke(this, e);

    /// <summary>
    /// Raises the <see cref="SoundLocationChanged"/> event.
    /// </summary>
    /// <param name="e">An <see cref="EventArgs"/> that contains the event data.</param>
    protected virtual void OnSoundLocationChanged(EventArgs e) => SoundLocationChanged?.Invoke(this, e);

    /// <summary>
    /// Raises the <see cref="StreamChanged"/> event.
    /// </summary>
    /// <param name="e">An <see cref="EventArgs"/> that contains the event data.</param>
    protected virtual void OnStreamChanged(EventArgs e) => StreamChanged?.Invoke(this, e);

    void ISerializable.GetObjectData(SerializationInfo info, StreamingContext context)
    {
        ArgumentNullException.ThrowIfNull(info);

        string soundLocation;
        Stream? stream;
        int loadTimeout;
        lock (_sync)
        {
            soundLocation = _soundLocation;
            stream = _stream;
            loadTimeout = Volatile.Read(ref _loadTimeout);
        }

        if (!string.IsNullOrEmpty(soundLocation))
        {
            info.AddValue(nameof(SoundLocation), soundLocation);
        }

        if (stream is not null)
        {
            info.AddValue(nameof(Stream), stream);
        }

        info.AddValue(nameof(LoadTimeout), loadTimeout);
    }

    /// <summary>
    /// Releases the unmanaged resources used by the <see cref="SoundPlayer"/> and optionally releases the managed resources.
    /// </summary>
    /// <param name="disposing"><see langword="true"/> to release both managed and unmanaged resources; <see langword="false"/> to release only unmanaged resources.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            CancelPendingLoad();
            Stop();
        }

        base.Dispose(disposing);
    }

    private void PlayInternal(bool loop, bool sync)
    {
        if (_disposed)
        {
            return;
        }

        Stop();

        WavAudioData? audio;
        bool hasSource;
        lock (_sync)
        {
            audio = _loadedAudio;
            hasSource = _stream is not null || !string.IsNullOrEmpty(_soundLocation);
        }

        if (audio is null)
        {
            if (!hasSource)
            {
                AudioBackendProvider.Current.PlaySystemSound(SystemSoundKind.Beep);
                return;
            }

            Load();
            lock (_sync)
            {
                audio = _loadedAudio;
            }
        }

        if (audio is null)
        {
            AudioBackendProvider.Current.PlaySystemSound(SystemSoundKind.Beep);
            return;
        }

        IAudioBackend backend = AudioBackendProvider.Current;
        if (sync)
        {
            backend.PlaySync(audio);
            return;
        }

        IAudioPlayback playback = backend.Play(audio, loop);
        IAudioPlayback? supersededPlayback = null;
        bool shouldStopNew = false;

        lock (_sync)
        {
            if (_disposed)
            {
                shouldStopNew = true;
            }
            else
            {
                supersededPlayback = _activePlayback;
                _activePlayback = playback;
            }
        }

        if (shouldStopNew)
        {
            playback.Stop();
            playback.Dispose();
        }
        else if (supersededPlayback is not null)
        {
            supersededPlayback.Stop();
            supersededPlayback.Dispose();
        }
    }

    private WavAudioData? LoadAudioDataCore(CancellationToken ct)
    {
        lock (_loadSync)
        {
            Stream? stream;
            string location;
            lock (_sync)
            {
                stream = _stream;
                location = _soundLocation;
            }

            byte[] rawBytes;
            if (stream is not null)
            {
                rawBytes = ReadAllBytes(stream, ct);
            }
            else if (!string.IsNullOrEmpty(location))
            {
                rawBytes = LoadFromLocation(location, ct);
            }
            else
            {
                return null;
            }

            return WavParser.Parse(rawBytes);
        }
    }

    private byte[] LoadFromLocation(string location, CancellationToken ct)
    {
        if (Uri.TryCreate(location, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            using var client = new HttpClient();
            int timeout = Volatile.Read(ref _loadTimeout);
            if (timeout > 0)
            {
                client.Timeout = TimeSpan.FromMilliseconds(timeout);
            }

            return client.GetByteArrayAsync(uri, ct).GetAwaiter().GetResult();
        }

        string path = Uri.TryCreate(location, UriKind.Absolute, out Uri? fileUri) && fileUri.IsFile
            ? fileUri.LocalPath
            : location;

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Sound file not found: '{path}'.", path);
        }

        return File.ReadAllBytes(path);
    }

    private static byte[] ReadAllBytes(Stream stream, CancellationToken ct)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        using var ms = new MemoryStream();
        byte[] buffer = new byte[16384];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private void CancelPendingLoad()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _loadCts;
            _loadCts = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The background load task already completed and disposed the CTS.
            }
        }
    }
}
