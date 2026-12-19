using System;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public static class PlacemakerImageUploadTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string reason)
            {
                if (!ok) throw new Exception("Image transfer: " + reason);
                count++;
            }
            foreach (string good in new[] { "사진 1.jpeg", "paint.png", "texture.JPG" })
                Check(RequestHandlers.PmSafeImageFile(good), good);
            foreach (string bad in new[] { "", "a", "../t.png", @"..\a.jpg", "x:bad.png", "a.png.", ".x.png",
                "/tmp/pass.png", "https://host/foo.png", "x.png\0.jpg", "image.svg", "X.jpg ", "x?.png", "a.png.exe" })
                Check(!RequestHandlers.PmSafeImageFile(bad), "unsafe file accepted");

            var header = JObject.Parse("{'length':4,'dryRun':true,'offset':0,'data':'AQI='}");
            Check(RequestHandlers.PmImageHeader(header), "first packet");
            void Bad(string field, JToken token)
            {
                var packet = (JObject)header.DeepClone();
                packet[field] = token;
                Check(!RequestHandlers.PmImageHeader(packet), field);
            }
            Bad("length", 0);
            Bad("length", 16 * 1024 * 1024 + 1);
            Bad("offset", -1);
            Bad("offset", 5);
            Bad("dryRun", "false");
            Bad("upload", "forged");
            Bad("data", 12);
            Bad("path", "arbitrary.png");
            var job = new RequestHandlers.ImageUpload(4, true);
            Check(job.Append(1, "AQI=") != null && job.Offset == 0, "out of order");
            Check(job.Append(0, "$$$") != null && job.Offset == 0, "bad base64");
            Check(job.Append(0, "AQI=") == null && job.Offset == 2, "first chunk");
            Check(job.Append(0, "AQI=") != null && job.Offset == 2, "replayed chunk");
            Check(job.Append(2, "AwQF") != null && job.Offset == 2, "overrun");
            Check(job.Append(2, "AwQ=") == null && job.Offset == 4 && job.Bytes[3] == 4, "last chunk");
            Check(job.Append(4, "AwQ=") != null, "closed transfer");
            header["upload"] = job.Id;
            header["offset"] = 4;
            Check(!RequestHandlers.PmImageHeader(header), "no extra bytes on poll");
            header.Remove("data");
            Check(RequestHandlers.PmImageHeader(header), "completion poll");
            header.Remove("dryRun");
            Check(!RequestHandlers.PmImageHeader(header), "missing mode");
            string key = RequestHandlers.PmImageName(job.Bytes, ".png");
            Check(RequestHandlers.PmSafeImageFile(key), "safe generated ID");
            Check(key == RequestHandlers.PmImageName(job.Bytes, ".png"), "stable resource ID");
            Check(key != RequestHandlers.PmImageName(new byte[4], ".png"), "distinct content");
            return count;
        }
    }
}
