using System;
using System.Buffers.Binary;
using System.Globalization;

namespace QuickAudioSwitcher.Core.Services
{
    public record AudioFormatInfo(
        int BitsPerSample,
        int SampleRateHz,
        int Channels,
        string FormatTag = "PCM")
    {
        public string DisplayLabel =>
            $"{BitsPerSample}-bit · {(SampleRateHz % 1000 == 0 ? (SampleRateHz / 1000).ToString(CultureInfo.InvariantCulture) : (SampleRateHz / 1000.0).ToString("0.#", CultureInfo.InvariantCulture))} kHz · {Channels}ch";
    }

    /// <summary>
    /// F-3 Audio Format Parser: parses binary WAVEFORMATEX (18 bytes) and WAVEFORMATEXTENSIBLE (40 bytes) blobs
    /// from WASAPI PKEY_AudioEngine_DeviceFormat.
    /// </summary>
    public static class AudioFormatParser
    {
        private const ushort WaveFormatPcm = 0x0001;
        private const ushort WaveFormatIeeeFloat = 0x0003;
        private const ushort WaveFormatExtensible = 0xFFFE;

        private const int WaveFormatExMinBytes = 18;
        private const int WaveFormatExtensibleMinBytes = 40;
        private const ushort ExtensibleCbSize = 22;

        // KSDATAFORMAT_SUBTYPE_PCM = 00000001-0000-0010-8000-00aa00389b71
        private static readonly Guid SubTypePcm = new(0x00000001, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);

        // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = 00000003-0000-0010-8000-00aa00389b71
        private static readonly Guid SubTypeIeeeFloat = new(0x00000003, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);

        public static AudioFormatInfo? ParseWaveFormatEx(ReadOnlySpan<byte> blob)
        {
            if (blob.Length < WaveFormatExMinBytes)
                return null;

            ushort formatTag = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(0, 2));
            ushort channels = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(2, 2));
            uint sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(4, 4));
            ushort bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(14, 2));
            ushort cbSize = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(16, 2));

            if (channels == 0 || sampleRate == 0 || sampleRate > int.MaxValue)
                return null;

            int effectiveBits = bitsPerSample;
            string tagLabel = formatTag switch
            {
                WaveFormatPcm => "PCM",
                WaveFormatIeeeFloat => "IEEE Float",
                WaveFormatExtensible => "Extensible",
                _ => $"0x{formatTag:X4}"
            };

            if (formatTag == WaveFormatExtensible && cbSize >= ExtensibleCbSize && blob.Length >= WaveFormatExtensibleMinBytes)
            {
                ushort validBitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(18, 2));
                if (validBitsPerSample > 0)
                {
                    effectiveBits = validBitsPerSample;
                }

                var subFormat = new Guid(blob.Slice(24, 16));
                if (subFormat == SubTypePcm)
                {
                    tagLabel = "PCM";
                }
                else if (subFormat == SubTypeIeeeFloat)
                {
                    tagLabel = "IEEE Float";
                }
                else
                {
                    tagLabel = "Extensible";
                }
            }

            if (effectiveBits <= 0)
                return null;

            return new AudioFormatInfo(effectiveBits, (int)sampleRate, channels, tagLabel);
        }
    }
}
