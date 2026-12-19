using System;
using System.Linq;

namespace CS2MCP
{
    public static class PlacemakerImageFormatTests
    {
        // Small solid-color fixtures. The progressive JPEG has multiple scans
        // and an FF 00 byte escape inside its entropy-coded data.
        private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAFUlEQVQI12P8//8/AwMDEwMDA4ICADkbAwPRhX8nAAAAAElFTkSuQmCC";
        private const string Jpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/wAALCAADAAIBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAACP/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AVL//2Q==";
        private const string Progressive = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/wgALCAACAAMBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAAB//aAAgBAQAAAAEp/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABBQJ//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQAGPwJ//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPyF//9oACAEBAAAAEP8A/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPxB//9k=";

        public static int Run()
        {
            int checks = 0;
            void Check(bool ok, string why)
            {
                if (!ok) throw new Exception(why);
                checks++;
            }
            bool Invalid(byte[] bytes) => RequestHandlers.ValidateStudioImage(bytes, out var ext, out int w, out int h) != null
                && ext == null && w == 0 && h == 0;
            void Fixture(string text, string expected, int width, int height)
            {
                byte[] bytes = Convert.FromBase64String(text);
                string problem = RequestHandlers.ValidateStudioImage(bytes, out var ext, out int w, out int h);
                Check(problem == null && ext == expected && w == width && h == height, problem ?? "wrong format or dimensions");
                Check(Enumerable.Range(0, bytes.Length).All(n => Invalid(bytes.Take(n).ToArray())), "truncated " + expected);
                Check(Invalid(bytes.Concat(new byte[] { 0 }).ToArray()), "trailing bytes after " + expected);
            }
            Fixture(Png, ".png", 2, 3);
            Fixture(Jpeg, ".jpg", 2, 3);
            Fixture(Progressive, ".jpg", 3, 2);
            var source = Convert.FromBase64String(Jpeg);
            Check(!Invalid(source.Concat(new byte[] { 255 }).ToArray()), "JPEG padding after EOI");
            Check(Invalid(source.Concat(source).ToArray()), "second JPEG after EOI");
            Check(Invalid(null) && Invalid(new byte[48]), "empty or bad signature");
            Check(Invalid(new byte[16 * 1024 * 1024 + 1]), "byte limit");

            byte[] png = Convert.FromBase64String(Png);
            png[42] ^= 1;
            Check(Invalid(png), "IDAT checksum");
            png[33] = 255;
            Check(Invalid(png), "oversized chunk");
            // These altered headers have matching checksums.
            Check(Invalid(Convert.FromBase64String(Png.Replace("AAIAAAADCAIAAAA2iEnW", "IAEAAAACCAIAAACQf66n"))), "PNG side limit");
            Check(Invalid(Convert.FromBase64String(Png.Replace("AAIAAAADCAIAAAA2iEnW", "E4kAABOICAIAAAA9OHui"))), "PNG pixel limit");

            byte[] jpeg = Convert.FromBase64String(Jpeg);
            int frame = Array.IndexOf(jpeg, (byte)0xC0);
            jpeg[frame + 6] = 0x20;
            Check(Invalid(jpeg), "JPEG side limit");
            jpeg[frame + 4] = jpeg[frame + 6] = 0x14;
            Check(Invalid(jpeg), "JPEG pixel limit");
            jpeg = Convert.FromBase64String(Jpeg);
            jpeg[frame + 1] = jpeg[frame + 2] = 0;
            Check(Invalid(jpeg), "zero JPEG segment length");
            jpeg = Convert.FromBase64String(Jpeg);
            jpeg[6] = 0xff;
            jpeg[7] = 0xd9;
            Check(!Invalid(jpeg), "ignore apparent EOI inside length-delimited metadata");
            Check(Invalid(jpeg.Take(frame - 1).Concat(new byte[] { 255, 217 }).ToArray()), "metadata only");
            return checks;
        }
    }
}
