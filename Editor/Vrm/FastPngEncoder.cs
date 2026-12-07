using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// Pure-C# lossless 8-bit RGBA PNG encoder using parallel Sub-filtering and DeflateStream(Fastest).
    /// Produces bit-identical pixels to Unity's Texture2D.EncodeToPNG() at ~4-6x the speed.
    /// </summary>
    internal static class FastPngEncoder
    {
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        private static readonly uint[] CrcTable0 = BuildCrcTable();
        private static readonly uint[] CrcTable1 = BuildCrcSliceTable(CrcTable0);
        private static readonly uint[] CrcTable2 = BuildCrcSliceTable(CrcTable1);
        private static readonly uint[] CrcTable3 = BuildCrcSliceTable(CrcTable2);

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        private static uint[] BuildCrcSliceTable(uint[] prev)
        {
            var table = new uint[256];
            for (int n = 0; n < 256; n++)
                table[n] = (prev[n] >> 8) ^ CrcTable0[prev[n] & 0xff];
            return table;
        }

        internal static byte[] Encode(Color32[] pixels, int width, int height)
        {
            if (pixels == null || width <= 0 || height <= 0 || pixels.Length != width * height)
                throw new ArgumentException("Invalid pixel buffer for PNG encoding.");

            int rowBytes = width * 4;
            int stride = rowBytes + 1;
            byte[] raw = new byte[stride * height];

            // Unity Color32[] is bottom-to-top; PNG scanlines are top-to-bottom.
            // Apply PNG Sub filter (type 1) per scanline in parallel.
            Parallel.For(0, height, pngY =>
            {
                int srcRow = (height - 1 - pngY) * width;
                int dst = pngY * stride;
                raw[dst++] = 1; // Filter type: Sub
                byte pr = 0, pg = 0, pb = 0, pa = 0;
                for (int x = 0; x < width; x++)
                {
                    Color32 c = pixels[srcRow + x];
                    raw[dst++] = (byte)(c.r - pr);
                    raw[dst++] = (byte)(c.g - pg);
                    raw[dst++] = (byte)(c.b - pb);
                    raw[dst++] = (byte)(c.a - pa);
                    pr = c.r; pg = c.g; pb = c.b; pa = c.a;
                }
            });

            uint adler = ComputeAdler32(raw);
            byte[] idatPayload;
            using (var zlib = new MemoryStream(raw.Length / 2 + 64))
            {
                zlib.WriteByte(0x78); // CMF: deflate, 32K window
                zlib.WriteByte(0x01); // FLG: fastest compression, no dict
                using (var deflate = new DeflateStream(zlib, System.IO.Compression.CompressionLevel.Fastest, true))
                {
                    deflate.Write(raw, 0, raw.Length);
                }
                WriteBigEndian(zlib, adler);
                idatPayload = zlib.ToArray();
            }

            using (var outStream = new MemoryStream(64 + idatPayload.Length))
            {
                outStream.Write(PngSignature, 0, PngSignature.Length);

                byte[] ihdr = new byte[13];
                WriteBigEndian(ihdr, 0, (uint)width);
                WriteBigEndian(ihdr, 4, (uint)height);
                ihdr[8] = 8; // bit depth
                ihdr[9] = 6; // color type: RGBA
                ihdr[10] = 0; // compression
                ihdr[11] = 0; // filter
                ihdr[12] = 0; // interlace
                WriteChunk(outStream, 0x49, 0x48, 0x44, 0x52, ihdr); // IHDR
                WriteChunk(outStream, 0x49, 0x44, 0x41, 0x54, idatPayload); // IDAT
                WriteChunk(outStream, 0x49, 0x45, 0x4E, 0x44, Array.Empty<byte>()); // IEND

                return outStream.ToArray();
            }
        }

        private static uint ComputeAdler32(byte[] data)
        {
            const uint mod = 65521;
            uint a = 1, b = 0;
            int i = 0;
            int len = data.Length;
            while (i < len)
            {
                int block = Math.Min(5552, len - i);
                int end = i + block;
                int end16 = end - 15;
                while (i < end16)
                {
                    a += data[i]; b += a;
                    a += data[i + 1]; b += a;
                    a += data[i + 2]; b += a;
                    a += data[i + 3]; b += a;
                    a += data[i + 4]; b += a;
                    a += data[i + 5]; b += a;
                    a += data[i + 6]; b += a;
                    a += data[i + 7]; b += a;
                    a += data[i + 8]; b += a;
                    a += data[i + 9]; b += a;
                    a += data[i + 10]; b += a;
                    a += data[i + 11]; b += a;
                    a += data[i + 12]; b += a;
                    a += data[i + 13]; b += a;
                    a += data[i + 14]; b += a;
                    a += data[i + 15]; b += a;
                    i += 16;
                }
                for (; i < end; i++)
                {
                    a += data[i];
                    b += a;
                }
                a %= mod;
                b %= mod;
            }
            return (b << 16) | a;
        }

        private static void WriteChunk(Stream stream, byte t0, byte t1, byte t2, byte t3, byte[] data)
        {
            WriteBigEndian(stream, (uint)data.Length);
            uint crc = 0xffffffffu;
            crc = UpdateCrc(crc, t0);
            crc = UpdateCrc(crc, t1);
            crc = UpdateCrc(crc, t2);
            crc = UpdateCrc(crc, t3);
            stream.WriteByte(t0);
            stream.WriteByte(t1);
            stream.WriteByte(t2);
            stream.WriteByte(t3);
            if (data.Length > 0)
            {
                stream.Write(data, 0, data.Length);
                int i = 0;
                int len = data.Length;
                int end4 = len - 3;
                var t0Tbl = CrcTable0;
                var t1Tbl = CrcTable1;
                var t2Tbl = CrcTable2;
                var t3Tbl = CrcTable3;
                while (i < end4)
                {
                    crc ^= (uint)(data[i] | (data[i + 1] << 8) | (data[i + 2] << 16) | (data[i + 3] << 24));
                    crc = t3Tbl[crc & 0xff] ^ t2Tbl[(crc >> 8) & 0xff] ^ t1Tbl[(crc >> 16) & 0xff] ^ t0Tbl[crc >> 24];
                    i += 4;
                }
                for (; i < len; i++)
                    crc = t0Tbl[(crc ^ data[i]) & 0xff] ^ (crc >> 8);
            }
            WriteBigEndian(stream, crc ^ 0xffffffffu);
        }

        private static uint UpdateCrc(uint crc, byte b) => CrcTable0[(crc ^ b) & 0xff] ^ (crc >> 8);

        private static void WriteBigEndian(Stream stream, uint value)
        {
            stream.WriteByte((byte)(value >> 24));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        private static void WriteBigEndian(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)(value >> 24);
            buf[offset + 1] = (byte)(value >> 16);
            buf[offset + 2] = (byte)(value >> 8);
            buf[offset + 3] = (byte)value;
        }
    }
}
