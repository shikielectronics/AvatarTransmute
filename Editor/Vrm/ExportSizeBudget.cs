using System;
using System.IO;

namespace AvatarTransmute
{
    internal static class ExportSizeBudget
    {
        internal static byte[] Build(Func<int, byte[]> generate, int initialSize, long maxBytes, out int usedSize)
        {
            if (initialSize < 32 || maxBytes <= 0) throw new ArgumentOutOfRangeException();
            usedSize = initialSize;
            while (true)
            {
                var bytes = generate(usedSize);
                if (bytes.LongLength <= maxBytes) return bytes;
                if (usedSize <= 32)
                    throw new InvalidOperationException($"VRMサイズが上限を超えています: {bytes.LongLength:N0} bytes / 上限{maxBytes:N0} bytes。画像を32pxまで縮小しても収まりません。メッシュ・BlendShape等を減らしてください。ファイルは保存していません。");
                int nextSize = Math.Max(32, usedSize / 2);
                UnityEngine.Debug.Log($"[AvatarTransmute] ExportSizeBudget retry: {bytes.LongLength:N0} bytes > limit {maxBytes:N0} bytes; reducing maxTextureSize {usedSize} -> {nextSize}");
                usedSize = nextSize;
            }
        }
    }
}
