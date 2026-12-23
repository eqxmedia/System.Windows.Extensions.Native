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
        return kind switch
        {
            SystemSoundKind.Asterisk => SynthesizeWarmChime(
                durationMs: 320,
                [
                    (523.25, 0.0, 12.0, 0.60),   // C5
                    (783.99, 85.0, 11.0, 0.55),  // G5
                ]),
            SystemSoundKind.Exclamation => SynthesizeWarmChime(
                durationMs: 420,
                [
                    // Crisp "KA-" transient
                    (659.25, 0.0, 26.0, 0.55),   // E5
                    (493.88, 0.0, 28.0, 0.40),   // B4
                    // Resonant "-zung" chord
                    (523.25, 75.0, 7.5, 0.55),   // C5
                    (392.00, 75.0, 7.0, 0.50),   // G4
                    (329.63, 75.0, 6.5, 0.42),   // E4
                ],
                harmonic2Weight: 0.24,
                harmonic3Weight: 0.09,
                masterGain: 0.44),
            SystemSoundKind.Hand => SynthesizeTwoToneSine(330.0, 220.0, 260),
            SystemSoundKind.Question => SynthesizeTwoToneSine(587.33, 880.0, 170),
            _ => SynthesizeSustainedTone(
                frequency: 560.0,
                durationMs: 260,
                gain: 0.42),
        };
    }

    private static WavAudioData SynthesizeTwoToneSine(double freq1, double freq2, int durationMs)
    {
        int sampleCount = (SampleRate * durationMs) / 1000;
        byte[] wav = CreateWavBuffer(sampleCount);
        Span<byte> span = wav;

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

    private static WavAudioData SynthesizeWarmChime(
        int durationMs,
        ReadOnlySpan<(double Frequency, double StartMs, double DecayRate, double Gain)> notes,
        double harmonic2Weight = 0.20,
        double harmonic3Weight = 0.05,
        double masterGain = 0.42)
    {
        int sampleCount = (SampleRate * durationMs) / 1000;
        byte[] wav = CreateWavBuffer(sampleCount);
        Span<byte> span = wav;

        const double AttackSeconds = 0.010;
        const double TailFadeSeconds = 0.035;
        double totalSeconds = sampleCount / (double)SampleRate;

        for (int i = 0; i < sampleCount; i++)
        {
            double t = i / (double)SampleRate;
            double mixed = 0.0;

            for (int n = 0; n < notes.Length; n++)
            {
                (double freq, double startMs, double decayRate, double gain) = notes[n];
                double localT = t - (startMs / 1000.0);
                if (localT < 0.0)
                {
                    continue;
                }

                double attack = localT < AttackSeconds
                    ? 0.5 * (1.0 - Math.Cos(Math.PI * localT / AttackSeconds))
                    : 1.0;

                double fundamentalEnv = Math.Exp(-decayRate * localT);
                double harmonic2Env = Math.Exp(-(decayRate * 1.9) * localT);
                double harmonic3Env = Math.Exp(-(decayRate * 3.0) * localT);

                double phase = 2.0 * Math.PI * freq * localT;
                double tone = (Math.Sin(phase) * fundamentalEnv)
                    + (harmonic2Weight * Math.Sin(2.0 * phase) * harmonic2Env)
                    + (harmonic3Weight * Math.Sin(3.0 * phase) * harmonic3Env);

                mixed += tone * attack * gain;
            }

            double remaining = totalSeconds - t;
            double endFade = remaining < TailFadeSeconds
                ? 0.5 * (1.0 - Math.Cos(Math.PI * remaining / TailFadeSeconds))
                : 1.0;

            double clamped = Math.Clamp(mixed * endFade * masterGain, -1.0, 1.0);
            short sample = (short)(clamped * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(44 + i * 2, 2), sample);
        }

        return WavParser.Parse(wav);
    }

    private static WavAudioData SynthesizeSustainedTone(double frequency, int durationMs, double gain)
    {
        int sampleCount = (SampleRate * durationMs) / 1000;
        byte[] wav = CreateWavBuffer(sampleCount);
        Span<byte> span = wav;

        const double AttackSeconds = 0.010;
        const double ReleaseSeconds = 0.035;
        double totalSeconds = sampleCount / (double)SampleRate;

        for (int i = 0; i < sampleCount; i++)
        {
            double t = i / (double)SampleRate;
            double attack = t < AttackSeconds
                ? 0.5 * (1.0 - Math.Cos(Math.PI * t / AttackSeconds))
                : 1.0;

            double remaining = totalSeconds - t;
            double release = remaining < ReleaseSeconds
                ? 0.5 * (1.0 - Math.Cos(Math.PI * remaining / ReleaseSeconds))
                : 1.0;

            double tone = Math.Sin(2.0 * Math.PI * frequency * t);
            double clamped = Math.Clamp(tone * attack * release * gain, -1.0, 1.0);
            short sample = (short)(clamped * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(44 + i * 2, 2), sample);
        }

        return WavParser.Parse(wav);
    }

    private static byte[] CreateWavBuffer(int sampleCount)
    {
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

        return wav;
    }
}
