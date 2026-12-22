using System.Buffers.Binary;
using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

public sealed class WavParserTests
{
    [Fact]
    public void Parse_ValidSynthesizedPcm_ExtractsExpectedMetadata()
    {
        WavAudioData synthesized = SystemSoundSynthesizer.Synthesize(SystemSoundKind.Beep);
        WavAudioData parsed = WavParser.Parse(synthesized.RawWavBytes);

        Assert.Equal((ushort)1, parsed.AudioFormat);
        Assert.Equal((ushort)1, parsed.Channels);
        Assert.Equal(44100, parsed.SampleRate);
        Assert.Equal((ushort)16, parsed.BitsPerSample);
        Assert.True(parsed.DataLength > 0);
    }

    [Fact]
    public void Parse_WaveFormatExtensibleAndExtraOddChunk_Succeeds()
    {
        // Build RIFF/WAVE with an odd-sized JUNK chunk (5 bytes + 1 pad byte), a 40-byte WAVE_FORMAT_EXTENSIBLE fmt chunk, and data chunk.
        byte[] wav = new byte[12 + (8 + 6) + (8 + 40) + (8 + 8)];
        Span<byte> s = wav;
        "RIFF"u8.CopyTo(s[0..4]);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..8], wav.Length - 8);
        "WAVE"u8.CopyTo(s[8..12]);

        // Odd-sized JUNK chunk (size = 5, padded to 6)
        int pos = 12;
        "JUNK"u8.CopyTo(s.Slice(pos, 4));
        BinaryPrimitives.WriteInt32LittleEndian(s.Slice(pos + 4, 4), 5);
        pos += 14;

        // WAVE_FORMAT_EXTENSIBLE fmt chunk (40 bytes) with SubFormat = 3 (IEEE Float)
        "fmt "u8.CopyTo(s.Slice(pos, 4));
        BinaryPrimitives.WriteInt32LittleEndian(s.Slice(pos + 4, 4), 40);
        int fmt = pos + 8;
        BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(fmt, 2), 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(fmt + 2, 2), 2);
        BinaryPrimitives.WriteInt32LittleEndian(s.Slice(fmt + 4, 4), 48000);
        BinaryPrimitives.WriteInt32LittleEndian(s.Slice(fmt + 8, 4), 48000 * 8);
        BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(fmt + 12, 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(fmt + 14, 2), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(fmt + 24, 2), 3); // IEEE Float SubFormat
        pos += 48;

        // data chunk
        "data"u8.CopyTo(s.Slice(pos, 4));
        BinaryPrimitives.WriteInt32LittleEndian(s.Slice(pos + 4, 4), 8);

        WavAudioData parsed = WavParser.Parse(wav);
        Assert.Equal((ushort)3, parsed.AudioFormat);
        Assert.True(parsed.IsIeeeFloat);
        Assert.Equal((ushort)2, parsed.Channels);
        Assert.Equal(48000, parsed.SampleRate);
        Assert.Equal(8, parsed.DataLength);
    }

    [Fact]
    public void Parse_InvalidHeadersOrUnsupportedFormat_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => WavParser.Parse(null!));
        Assert.Throws<InvalidOperationException>(() => WavParser.Parse([1, 2, 3, 4]));
        Assert.Throws<InvalidOperationException>(() => WavParser.Parse(new byte[64]));

        // Missing data chunk
        byte[] missingData = new byte[44];
        "RIFF"u8.CopyTo(missingData.AsSpan(0, 4));
        "WAVE"u8.CopyTo(missingData.AsSpan(8, 4));
        "fmt "u8.CopyTo(missingData.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(missingData.AsSpan(16, 4), 16);
        Assert.Throws<InvalidOperationException>(() => WavParser.Parse(missingData));

        // Unsupported audio format tag (2 = ADPCM)
        WavAudioData valid = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 8);
        byte[] badFormat = (byte[])valid.RawWavBytes.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(badFormat.AsSpan(20, 2), 2);
        Assert.Throws<InvalidOperationException>(() => WavParser.Parse(badFormat));

        // Invalid parameters (0 channels)
        byte[] zeroChannels = (byte[])valid.RawWavBytes.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(zeroChannels.AsSpan(22, 2), 0);
        Assert.Throws<InvalidOperationException>(() => WavParser.Parse(zeroChannels));
    }
}
