#if !BROWSER
namespace System.Media.Internals;

internal sealed class AudioMixer
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int ChunkFrames = 1024;
    public const int ChunkSamples = ChunkFrames * Channels;

#if NET9_0_OR_GREATER
    private readonly Lock _lock = new();
#else
    private readonly object _lock = new();
#endif
    private readonly List<AudioMixerVoice> _voices = [];
    private readonly List<AudioMixerVoice> _activeVoices = [];
    private readonly List<AudioMixerVoice> _justFinished = [];
    private readonly List<AudioMixerVoice> _deferredCompletion = [];
    private bool _running;

    public bool Enqueue(AudioMixerVoice voice)
    {
        lock (_lock)
        {
            if (voice.IsStopped)
            {
                voice.MarkCompleted();
                return false;
            }

            _voices.Add(voice);
            if (!_running)
            {
                _running = true;
                return true;
            }

            return false;
        }
    }

    public bool MixNextChunk(Span<float> mixBuffer, int outputFrames, out bool stoppedByCaller)
    {
        stoppedByCaller = false;
        _activeVoices.Clear();
        _justFinished.Clear();

        lock (_lock)
        {
            for (int i = _voices.Count - 1; i >= 0; i--)
            {
                AudioMixerVoice voice = _voices[i];
                if (voice.IsStopped)
                {
                    stoppedByCaller = true;
                    voice.MarkCompleted();
                    _voices.RemoveAt(i);
                }
            }

            if (_voices.Count == 0)
            {
                _running = false;
                return false;
            }

            _activeVoices.AddRange(_voices);
        }

        mixBuffer.Clear();

        for (int i = 0; i < _activeVoices.Count; i++)
        {
            AudioMixerVoice voice = _activeVoices[i];
            if (voice.MixInto(mixBuffer, outputFrames, SampleRate))
            {
                if (voice.IsStopped)
                {
                    stoppedByCaller = true;
                }

                _justFinished.Add(voice);
            }
        }

        for (int i = 0; i < mixBuffer.Length; i++)
        {
            mixBuffer[i] = Math.Clamp(mixBuffer[i], -1.0f, 1.0f);
        }

        return true;
    }

    public void FinishChunk()
    {
        if (_justFinished.Count == 0)
        {
            return;
        }

        bool hasRemainingVoices;
        lock (_lock)
        {
            for (int i = 0; i < _justFinished.Count; i++)
            {
                _voices.Remove(_justFinished[i]);
            }

            hasRemainingVoices = _voices.Count > 0;
        }

        if (hasRemainingVoices)
        {
            for (int i = 0; i < _justFinished.Count; i++)
            {
                _justFinished[i].MarkCompleted();
            }
        }
        else
        {
            _deferredCompletion.AddRange(_justFinished);
        }

        _justFinished.Clear();
    }

    public void CompleteDeferred()
    {
        for (int i = 0; i < _deferredCompletion.Count; i++)
        {
            _deferredCompletion[i].MarkCompleted();
        }

        _deferredCompletion.Clear();
    }

    public void FailAllVoices()
    {
        lock (_lock)
        {
            for (int i = 0; i < _voices.Count; i++)
            {
                _voices[i].MarkCompleted();
            }

            _voices.Clear();
            _running = false;
        }

        CompleteDeferred();
        _justFinished.Clear();
    }

    public static void ConvertFloatToInt16(ReadOnlySpan<float> source, Span<short> destination)
    {
        int count = Math.Min(source.Length, destination.Length);
        for (int i = 0; i < count; i++)
        {
            float clamped = Math.Clamp(source[i], -1.0f, 1.0f);
            destination[i] = (short)MathF.Round(clamped * short.MaxValue);
        }
    }
}
#endif
