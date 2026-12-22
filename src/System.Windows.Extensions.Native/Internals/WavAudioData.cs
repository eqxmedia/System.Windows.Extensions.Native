namespace System.Media.Internals;

internal sealed class WavAudioData
{
    public required byte[] RawWavBytes { get; init; }
    public required int DataOffset { get; init; }
    public required int DataLength { get; init; }
    public required ushort AudioFormat { get; init; } // 1 = PCM, 3 = IEEE Float
    public required ushort Channels { get; init; }
    public required int SampleRate { get; init; }
    public required int ByteRate { get; init; }
    public required ushort BlockAlign { get; init; }
    public required ushort BitsPerSample { get; init; }

    public ReadOnlySpan<byte> PcmSpan => RawWavBytes.AsSpan(DataOffset, DataLength);

    public bool IsIeeeFloat => AudioFormat == 3;
}
