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

        bool foundFmt = false;
        bool foundData = false;
        ushort audioFormat = 0;
        ushort channels = 0;
        int sampleRate = 0;
        int byteRate = 0;
        ushort blockAlign = 0;
        ushort bitsPerSample = 0;
        int dataOffset = 0;
        int dataLength = 0;

        int pos = 12;
        while (pos + 8 <= span.Length)
        {
            uint chunkId = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos, 4));
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos + 4, 4));
            int chunkDataStart = pos + 8;

            if (chunkDataStart > span.Length)
            {
                break;
            }

            int available = Math.Min((int)Math.Min(chunkSize, int.MaxValue), span.Length - chunkDataStart);

            if (chunkId == FmtTag && available >= 16)
            {
                ReadOnlySpan<byte> fmt = span.Slice(chunkDataStart, available);
                audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(fmt[0..2]);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..4]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(fmt[4..8]);
                byteRate = BinaryPrimitives.ReadInt32LittleEndian(fmt[8..12]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(fmt[12..14]);
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..16]);

                // Handle WAVE_FORMAT_EXTENSIBLE (0xFFFE) by inspecting the SubFormat GUID's first 2 bytes.
                if (audioFormat == 0xFFFE && available >= 40)
                {
                    audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(fmt[24..26]);
                }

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

            // Chunks are word-aligned (padded to even byte boundary).
            long advance = 8L + chunkSize + (chunkSize & 1u);
            if (advance <= 0 || pos + advance > span.Length)
            {
                break;
            }

            pos += (int)advance;
        }

        if (!foundFmt || !foundData)
        {
            throw new InvalidOperationException("The WAV file is missing a required 'fmt ' or 'data' chunk.");
        }

        if (audioFormat is not (1 or 3))
        {
            throw new InvalidOperationException($"Unsupported WAV audio format tag: {audioFormat}. Only PCM (1) and IEEE Float (3) are supported.");
        }

        if (channels == 0 || sampleRate <= 0 || bitsPerSample == 0 || blockAlign == 0)
        {
            throw new InvalidOperationException("The WAV file contains invalid audio format parameters.");
        }

        return new WavAudioData
        {
            RawWavBytes = wavBytes,
            DataOffset = dataOffset,
            DataLength = dataLength,
            AudioFormat = audioFormat,
            Channels = channels,
            SampleRate = sampleRate,
            ByteRate = byteRate,
            BlockAlign = blockAlign,
            BitsPerSample = bitsPerSample,
        };
    }
}
