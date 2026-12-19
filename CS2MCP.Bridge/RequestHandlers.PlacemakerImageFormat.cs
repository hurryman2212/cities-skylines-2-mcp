namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Validate the complete container before invoking Placemaker's decoder.
        // The decoder remains responsible for the compressed pixel data.
        internal static string ValidateStudioImage(byte[] bytes, out string extension, out int width, out int height)
        {
            extension = null;
            width = height = 0;
            if (bytes == null || bytes.Length < 8) return "missing or truncated image";
            if (bytes.Length > 16 * 1024 * 1024) return "image exceeds 16 MiB";
            bool png = ImageFormat.U32(bytes, 0) == 0x89504E47 && ImageFormat.U32(bytes, 4) == 0x0D0A1A0A;
            if (!png && ImageFormat.U16(bytes, 0) != 0xFFD8) return "expected PNG or JPEG";
            int w, h;
            string error = png ? ImageFormat.Png(bytes, out w, out h) : ImageFormat.Jpeg(bytes, out w, out h);
            if (error != null) return error;
            extension = png ? ".png" : ".jpg";
            width = w;
            height = h;
            return null;
        }

        private static class ImageFormat
        {
            private const string SizeError = "image dimensions must be positive, at most 8192 per side and 25 million pixels";
            private static bool Fits(int w, int h) => w > 0 && h > 0 && w <= 8192 && h <= 8192 && w * h <= 25000000;
            internal static int U16(byte[] b, int p) => (b[p] << 8) | b[p + 1];
            internal static uint U32(byte[] b, int p) => ((uint)U16(b, p) << 16) | (uint)U16(b, p + 2);

            private static readonly uint[] Crc = CrcTable();

            private static uint[] CrcTable()
            {
                var table = new uint[256];
                for (uint i = 0; i < table.Length; i++)
                {
                    uint c = i;
                    for (int j = 0; j < 8; j++)
                        c = (c >> 1) ^ ((c & 1) == 0 ? 0u : 0xEDB88320u);
                    table[i] = c;
                }
                return table;
            }

            internal static string Png(byte[] b, out int w, out int h)
            {
                w = h = 0;
                bool palette = false, data = false, ended = false;
                int depth = 0, color = 0, compressed = 0;
                for (int p = 8; p <= b.Length - 12;)
                {
                    uint length = U32(b, p);
                    if (length > b.Length - p - 12) return "truncated PNG chunk";
                    int n = (int)length, start = p + 8, end = start + n;
                    uint type = U32(b, p + 4);
                    if (p == 8 && type != 0x49484452) return "PNG must start with IHDR";
                    uint crc = uint.MaxValue;
                    for (int i = p + 4; i < end; i++) crc = (crc >> 8) ^ Crc[(crc ^ b[i]) & 255];
                    if (~crc != U32(b, end)) return "PNG chunk checksum mismatch";

                    switch (type)
                    {
                        case 0x49484452: // IHDR
                            if (p != 8 || n != 13) return "invalid PNG header";
                            w = unchecked((int)U32(b, start));
                            h = unchecked((int)U32(b, start + 4));
                            if (!Fits(w, h)) return SizeError;
                            depth = b[start + 8];
                            color = b[start + 9];
                            bool validDepth = color switch
                            {
                                0 => depth is 1 or 2 or 4 or 8 or 16,
                                3 => depth is 1 or 2 or 4 or 8,
                                2 or 4 or 6 => depth is 8 or 16,
                                _ => false
                            };
                            if (!validDepth || b[start + 10] != 0 || b[start + 11] != 0 || b[start + 12] > 1)
                                return "invalid PNG image parameters";
                            break;
                        case 0x504C5445: // PLTE
                            if (palette || data || n == 0 || n % 3 != 0 || n > 768 || color is 0 or 4
                                || (color == 3 && n / 3 > (1 << depth))) return "invalid PNG palette";
                            palette = true;
                            break;
                        case 0x49444154: // IDAT
                            if (ended || (color == 3 && !palette)) return "invalid PNG image data sequence";
                            data = true;
                            compressed += n;
                            break;
                        case 0x49454E44: // IEND
                            return n == 0 && end + 4 == b.Length && compressed >= 6 ? null : "invalid PNG ending or image data";
                        default:
                            if ((b[p + 4] & 32) == 0) return "unsupported critical PNG chunk";
                            if (data) ended = true;
                            break;
                    }
                    p = end + 4;
                }
                return "missing PNG ending";
            }

            internal static string Jpeg(byte[] b, out int w, out int h)
            {
                w = h = 0;
                int components = 0, p = 2;
                bool scan = false, sawScan = false, data = false;
                while (p < b.Length)
                {
                    if (b[p++] != 0xFF)
                    {
                        if (!scan) return "invalid JPEG marker";
                        data = true;
                        continue;
                    }
                    while (p < b.Length && b[p] == 0xFF) p++;
                    if (p == b.Length) return "truncated JPEG marker";
                    int marker = b[p++];
                    // Entropy-coded scans can contain escaped FF bytes and
                    // restart markers. Progressive files contain multiple scans.
                    if (scan && marker == 0) { data = true; continue; }
                    if (scan && !data) return "empty JPEG scan";
                    if (scan && marker >= 0xD0 && marker <= 0xD7) { data = false; continue; }
                    scan = false;
                    if (marker == 0xD9)
                    {
                        // Some encoders leave FF padding after EOI. Reject other
                        // trailing data, including a second concatenated image.
                        while (p < b.Length && b[p] == 0xFF) p++;
                        return sawScan && p == b.Length ? null : "invalid JPEG ending";
                    }
                    if (p > b.Length - 2) return "truncated JPEG segment";
                    int n = U16(b, p);
                    if (n < 2 || n > b.Length - p) return "invalid JPEG segment length";
                    if (marker is 0xC0 or 0xC1 or 0xC2)
                    {
                        if (components != 0 || n < 8 || b[p + 2] != 8) return "invalid JPEG frame";
                        h = U16(b, p + 3);
                        w = U16(b, p + 5);
                        if (!Fits(w, h)) return SizeError;
                        components = b[p + 7];
                        if (components < 1 || components > 4 || n != 8 + components * 3) return "invalid JPEG components";
                    }
                    else if (marker == 0xDA)
                    {
                        if (n < 6 || b[p + 2] == 0 || b[p + 2] > components || n != 6 + 2 * b[p + 2])
                            return "invalid JPEG scan header";
                        scan = sawScan = true;
                        data = false;
                    }
                    else if (marker != 0xC4 && marker != 0xDB && marker != 0xDD && marker != 0xFE
                        && (marker < 0xE0 || marker > 0xEF)) return "unsupported JPEG marker";
                    p += n;
                }
                return "missing JPEG ending";
            }
        }
    }
}
