using System.Buffers.Binary;

namespace System.Media.Internals;

internal static class WavParser
{
    private const uint RiffTag = 0x46464952; // "RIFF"
    private const uint WaveTag = 0x45564157; // "WAVE"
    private const uint FmtTag = 0x20746D66;  // "fmt "
    private const uint DataTag = 0x61746164; // "data"

    public static WavAudioData Parse(byte[] wavBytes)
    {
        ValidateRiffHeader(wavBytes);
        ReadOnlySpan<byte> span = wavBytes;

        bool foundFmt = false;
        bool foundData = false;
        WavFormat format = default;
        int dataOffset = 0;
        int dataLength = 0;

        int pos = 12;
        while (pos + 8 <= span.Length)
        {
            uint chunkId = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos, 4));
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos + 4, 4));
            int chunkDataStart = pos + 8;
            int available = Math.Min((int)Math.Min(chunkSize, int.MaxValue), span.Length - chunkDataStart);

            if (chunkId == FmtTag && available >= 16)
            {
                format = ParseFmtChunk(span.Slice(chunkDataStart, available));
                foundFmt = true;
            }
            else if (chunkId == DataTag)
            {
                dataOffset = chunkDataStart;
                dataLength = available;
                foundData = true;
                if (foundFmt)
                {
                    break;
                }
            }

            if (!TryAdvanceChunk(span.Length, chunkSize, ref pos))
            {
                break;
            }
        }

        ValidateFormat(foundFmt, foundData, format);

        return new WavAudioData
        {
            RawWavBytes = wavBytes,
            DataOffset = dataOffset,
            DataLength = dataLength,
            AudioFormat = format.AudioFormat,
            Channels = format.Channels,
            SampleRate = format.SampleRate,
            ByteRate = format.ByteRate,
            BlockAlign = format.BlockAlign,
            BitsPerSample = format.BitsPerSample,
        };
    }

    private static void ValidateRiffHeader(byte[] wavBytes)
    {
        ArgumentNullException.ThrowIfNull(wavBytes);
        if (wavBytes.Length < 44)
        {
            throw new InvalidOperationException("The audio data is not a valid WAV file (header too short).");
        }

        ReadOnlySpan<byte> span = wavBytes;
        if (BinaryPrimitives.ReadUInt32LittleEndian(span[0..4]) != RiffTag
            || BinaryPrimitives.ReadUInt32LittleEndian(span[8..12]) != WaveTag)
        {
            throw new InvalidOperationException("The audio data is not a valid RIFF/WAVE file.");
        }
    }

    private static WavFormat ParseFmtChunk(ReadOnlySpan<byte> fmt)
    {
        ushort audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(fmt[0..2]);
        ushort channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..4]);
        int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(fmt[4..8]);
        int byteRate = BinaryPrimitives.ReadInt32LittleEndian(fmt[8..12]);
        ushort blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(fmt[12..14]);
        ushort bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..16]);

        // Handle WAVE_FORMAT_EXTENSIBLE (0xFFFE) by inspecting the SubFormat GUID's first 2 bytes.
        if (audioFormat == 0xFFFE && fmt.Length >= 40)
        {
            audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(fmt[24..26]);
        }

        return new WavFormat(audioFormat, channels, sampleRate, byteRate, blockAlign, bitsPerSample);
    }

    private static bool TryAdvanceChunk(int totalLength, uint chunkSize, ref int pos)
    {
        // Chunks are word-aligned (padded to even byte boundary).
        long advance = 8L + chunkSize + (chunkSize & 1u);
        if (advance <= 0 || pos + advance > totalLength)
        {
            return false;
        }

        pos += (int)advance;
        return true;
    }

    private static void ValidateFormat(bool foundFmt, bool foundData, WavFormat format)
    {
        if (!foundFmt || !foundData)
        {
            throw new InvalidOperationException("The WAV file is missing a required 'fmt ' or 'data' chunk.");
        }

        if (format.AudioFormat is not (1 or 3))
        {
            throw new InvalidOperationException($"Unsupported WAV audio format tag: {format.AudioFormat}. Only PCM (1) and IEEE Float (3) are supported.");
        }

        if (format.Channels == 0 || format.SampleRate <= 0 || format.BitsPerSample == 0 || format.BlockAlign == 0)
        {
            throw new InvalidOperationException("The WAV file contains invalid audio format parameters.");
        }
    }

    private readonly record struct WavFormat(
        ushort AudioFormat,
        ushort Channels,
        int SampleRate,
        int ByteRate,
        ushort BlockAlign,
        ushort BitsPerSample);
}
