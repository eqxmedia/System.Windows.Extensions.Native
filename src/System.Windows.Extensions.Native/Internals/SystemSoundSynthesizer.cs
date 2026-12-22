using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace System.Media.Internals;

internal static class SystemSoundSynthesizer
{
    private const int SampleRate = 44100;
    private static readonly ConcurrentDictionary<SystemSoundKind, WavAudioData> s_cache = new();

    public static WavAudioData Synthesize(SystemSoundKind kind)
    {
        return s_cache.GetOrAdd(kind, static k => SynthesizeCore(k));
    }

    private static WavAudioData SynthesizeCore(SystemSoundKind kind)
    {
        (double freq1, double freq2, int durationMs) = kind switch
        {
            SystemSoundKind.Asterisk => (880.0, 1174.66, 160),
            SystemSoundKind.Exclamation => (660.0, 523.25, 220),
            SystemSoundKind.Hand => (330.0, 220.0, 260),
            SystemSoundKind.Question => (587.33, 880.0, 170),
            _ => (800.0, 800.0, 140),
        };

        int sampleCount = (SampleRate * durationMs) / 1000;
        int dataLength = sampleCount * sizeof(short);
        byte[] wav = new byte[44 + dataLength];
        Span<byte> span = wav;

        // RIFF header
        "RIFF"u8.CopyTo(span[0..4]);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..8], 36 + dataLength);
        "WAVE"u8.CopyTo(span[8..12]);

        // fmt chunk (16-bit signed mono PCM)
        "fmt "u8.CopyTo(span[12..16]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..20], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..22], 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..24], 1); // Mono
        BinaryPrimitives.WriteInt32LittleEndian(span[24..28], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..32], SampleRate * sizeof(short));
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..34], sizeof(short));
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..36], 16);

        // data chunk
        "data"u8.CopyTo(span[36..40]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..44], dataLength);

        int half = sampleCount / 2;
        for (int i = 0; i < sampleCount; i++)
        {
            double t = i / (double)SampleRate;
            double freq = i < half ? freq1 : freq2;
            double fadeIn = Math.Min(1.0, i / 400.0);
            double fadeOut = Math.Min(1.0, (sampleCount - 1 - i) / 900.0);
            double envelope = fadeIn * fadeOut * 0.28;
            short sample = (short)(Math.Sin(2.0 * Math.PI * freq * t) * envelope * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(44 + i * 2, 2), sample);
        }

        return WavParser.Parse(wav);
    }
}
