#if !BROWSER
using System.Buffers.Binary;

namespace System.Media.Internals;

internal sealed class AudioMixerVoice : IAudioPlayback
{
    private readonly WavAudioData _wav;
    private readonly bool _loop;
    private readonly int _totalFrames;
    private readonly ManualResetEventSlim _completed = new(false);
    private double _framePosition;
    private bool _stopped;
    private int _disposed;

    public AudioMixerVoice(WavAudioData wav, bool loop)
    {
        _wav = wav;
        _loop = loop;
        _totalFrames = wav.BlockAlign > 0 ? wav.DataLength / wav.BlockAlign : 0;
    }

    public bool IsStopped => Volatile.Read(ref _stopped);

    public static bool IsSupportedWav(WavAudioData wav)
    {
        if (wav.DataLength <= 0
            || wav.SampleRate <= 0
            || wav.Channels is <= 0 or > 32
            || wav.BlockAlign <= 0)
        {
            return false;
        }

        if (wav.IsIeeeFloat)
        {
            return wav.BitsPerSample == 32;
        }

        return wav.BitsPerSample is 8 or 16 or 24 or 32;
    }

    public bool MixInto(Span<float> mixBuffer, int outputFrames, int outputSampleRate)
    {
        if (IsStopped || _totalFrames <= 0)
        {
            return true;
        }

        double step = (double)_wav.SampleRate / outputSampleRate;

        for (int outFrame = 0; outFrame < outputFrames; outFrame++)
        {
            if (IsStopped || !TryResolveFrameIndices(out int i0, out int i1, out float frac))
            {
                return true;
            }

            ReadStereoFrame(_wav, i0, out float l0, out float r0);
            ReadStereoFrame(_wav, i1, out float l1, out float r1);

            int outIdx = outFrame * 2;
            mixBuffer[outIdx] += l0 + ((l1 - l0) * frac);
            mixBuffer[outIdx + 1] += r0 + ((r1 - r0) * frac);

            _framePosition += step;
        }

        return !_loop && _framePosition >= _totalFrames;
    }

    private bool TryResolveFrameIndices(out int i0, out int i1, out float frac)
    {
        if (_framePosition >= _totalFrames)
        {
            if (!_loop)
            {
                i0 = 0;
                i1 = 0;
                frac = 0f;
                return false;
            }

            _framePosition %= _totalFrames;
        }

        i0 = (int)_framePosition;
        frac = (float)(_framePosition - i0);
        int next = i0 + 1;
        if (next < _totalFrames)
        {
            i1 = next;
        }
        else
        {
            i1 = _loop ? 0 : i0;
        }
        return true;
    }

    public void Wait()
    {
        _completed.Wait();
    }

    public void MarkCompleted()
    {
        _completed.Set();
    }

    public void Stop()
    {
        Volatile.Write(ref _stopped, true);
        _completed.Set();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Stop();
    }

    private static void ReadStereoFrame(WavAudioData wav, int frameIndex, out float left, out float right)
    {
        int offset = wav.DataOffset + (frameIndex * wav.BlockAlign);
        ReadOnlySpan<byte> data = wav.RawWavBytes;
        int channels = wav.Channels;

        left = ReadSample(data, offset, wav.BitsPerSample, wav.IsIeeeFloat);
        if (channels == 1)
        {
            right = left;
            return;
        }

        int bytesPerSample = wav.BitsPerSample / 8;
        right = ReadSample(data, offset + bytesPerSample, wav.BitsPerSample, wav.IsIeeeFloat);
    }

    private static float ReadSample(ReadOnlySpan<byte> data, int offset, ushort bitsPerSample, bool isFloat)
    {
        if (isFloat && bitsPerSample == 32)
        {
            return BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset, 4));
        }

        return bitsPerSample switch
        {
            8 => (data[offset] - 128) / 128.0f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(data.Slice(offset, 2)) / 32768.0f,
            24 => ReadInt24(data.Slice(offset, 3)) / 8388608.0f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4)) / 2147483648.0f,
            _ => 0.0f,
        };
    }

    private static int ReadInt24(ReadOnlySpan<byte> bytes)
    {
        int value = bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);
        if ((value & 0x800000) != 0)
        {
            value |= unchecked((int)0xFF000000);
        }

        return value;
    }
}
#endif
