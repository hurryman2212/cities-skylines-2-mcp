using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Entities;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Placemaker 2 keeps legacy Studio stamps in a save but no longer
        // draws them on load. Render picture layers to transparent color and
        // submit the resulting stamp to the current Decal Maker instead.
        private sealed class PictureStamp
        {
            public readonly string Ticket = Guid.NewGuid().ToString("N");
            public readonly DateTime Created = DateTime.UtcNow;
            public Entity City;
            public WeakReference Record;
            public StudioCommand Command;
            public int Version;
            public Task<(ImageUpload Upload, float Span)> Render;
        }

        private PictureStamp m_PictureStamp;

        private BridgeResponse PmPictureStamp(Assembly mod, StudioCommand command)
        {
            var studio = new MaterialLibrary(mod);
            object asset = studio.Find(command.Material);
            if (asset == null) return BridgeResponse.Error(404, "missing Studio decal");
            var definition = MaterialLibrary.Export(asset);
            if (!(definition["layers"] is JArray layers) || !layers.Any(l => (string)l["kind"] == "picture"))
                return null;
            foreach (var layer in layers)
            {
                string error = studio.Validate((string)layer["kind"], (JObject)layer["values"], true, true);
                if (error != null) return BridgeResponse.Error(409, error);
            }
            if (command.DryRun)
                return BridgeResponse.Json(new
                {
                    dryRun = true, valid = true, accepted = false, images = studio.Images,
                    note = "Placement adds a flattened PNG to the library. Uses the nearest Decal Maker scale and its undo history.",
                });
            if (!TryGetCity(out Entity city, out var issue)) return issue;
            var record = PmImageRecord(mod);
            if (record == null) return BridgeResponse.Error(409, "Studio is not ready for this city");
            if (m_PictureStamp != null && ReferenceEquals(m_PictureStamp.Record.Target, record)
                && (DateTime.UtcNow - m_PictureStamp.Created).TotalSeconds < 45)
                return BridgeResponse.Error(409, "another Studio picture is being rendered");
            object copy = PmProjectApi.Call(asset, "Clone");
            var job = new PictureStamp
            {
                City = city, Record = new WeakReference(record), Command = command, Version = (int)PmProjectApi.Read(asset, "Version"),
                Render = Task.Run(() => RenderStamp(mod, copy)),
            };
            m_PictureStamp = job;
            return BridgeResponse.Json(new { pictureJob = job.Ticket, accepted = false });
        }

        private static (ImageUpload, float) RenderStamp(Assembly mod, object copy)
        {
            const int size = 512;
            var designer = PmProjectApi.TypeOf(mod, "Core.Studio.Materials.DecalDesigner");
            var method = designer.GetMethod("Render", new[] {
                copy.GetType(), typeof(string), typeof(int), typeof(float).MakeByRefType(), typeof(int)
            });
            object[] args = { copy, "stamp", size, 0f, 0 };
            object rendered = method.Invoke(null, args);
            var pixels = (byte[])PmProjectApi.Read(rendered, "Albedo");
            if (pixels == null || pixels.Length != size * size * 4 || !StampHasAlpha(pixels))
                throw new InvalidDataException("empty Studio picture");
            var image = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Core.Studio.StudioImage"), size, size);
            PmProjectApi.Set(image, "Rgba", pixels);
            string dir = Path.Combine(Path.GetTempPath(), "CS2MCP-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "stamp.png");
            try
            {
                PmProjectApi.Call(PmProjectApi.TypeOf(mod, StudioImageType), "WritePng", path, image);
                byte[] png = File.ReadAllBytes(path);
                if (ValidateStudioImage(png, out _, out int w, out int h) != null || w != size || h != size)
                    throw new InvalidDataException("invalid Studio picture");
                var upload = new ImageUpload(png.Length, false) { File = PmImageName(png, ".png") };
                Buffer.BlockCopy(png, 0, upload.Bytes, 0, png.Length);
                return (upload, (float)args[3]);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                if (Directory.Exists(dir)) Directory.Delete(dir);
            }
        }

        internal static bool StampHasAlpha(byte[] pixels)
        {
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] > 0) return true;
            return false;
        }

        private BridgeResponse PmFinishStamp(BridgeRequest request, Assembly mod)
        {
            var job = m_PictureStamp;
            if (request.Method != "POST" || job == null || !request.Query.TryGetValue("ticket", out string ticket)
                || ticket != job.Ticket) return BridgeResponse.Error(409, "no matching picture operation");
            if ((DateTime.UtcNow - job.Created).TotalSeconds > 45 || !TryGetCity(out Entity city, out _) || city != job.City
                || !(job.Record.Target is object record) || !ReferenceEquals(record, PmImageRecord(mod)))
            {
                m_PictureStamp = null;
                return BridgeResponse.Error(409, "the city or pending image changed");
            }
            var pending = BridgeResponse.Json(new { pictureJob = ticket, accepted = false });
            if (!job.Render.IsCompleted) return pending;
            m_PictureStamp = null;
            if (job.Render.IsFaulted)
            {
                Mod.Log.Warn("Placemaker picture: " + job.Render.Exception.GetBaseException().Message);
                return BridgeResponse.Error(409, "could not render the decal layers to a visible image");
            }
            var (upload, span) = job.Render.Result;
            var command = job.Command;
            object design = new MaterialLibrary(mod).Find(command.Material);
            if (design == null || (int)PmProjectApi.Read(design, "Version") != job.Version)
                return BridgeResponse.Error(409, "the source decal changed during rendering");
            var images = PmProjectApi.TypeOf(mod, StudioImageType);
            if (!upload.Started)
            {
                upload.Started = true;
                PmCopyImage(images, upload);
            }
            if (upload.Copy.Task.IsCompleted && !PmSafeImageFile(upload.Copy.Task.Result))
                return BridgeResponse.Error(409, "could not import rendered decal");
            if (!upload.Copy.Task.IsCompleted || !PmImageAvailable(mod, upload.Copy.Task.Result))
            {
                if (upload.Copy.Task.IsCompleted && PmImageEntries(mod).Any(item =>
                    PmProjectApi.Text(item, "File") == upload.Copy.Task.Result && (int)PmProjectApi.Read(item, "State") == 3))
                    return BridgeResponse.Error(409, "Studio rejected the rendered image");
                PmProjectApi.Call(images, "Poll", false);
                m_PictureStamp = job;
                return pending;
            }
            string file = upload.Copy.Task.Result;
            // A picture stamp is 2 metres at scale 1. Use the nearest native size.
            float scale = MakerScales(mod).OrderBy(s => Math.Abs(2 * s - span * command.Scale)).First();
            string source = command.Material;
            command.Material = "maker:picture/picture";
            command.Scale = scale;
            command.MakerSettings = JsonConvert.SerializeObject(new
                { image = file, fade = 0, transparency = 0, colorVariation = 0, tint = 0, contrast = 50 });
            var result = MakerEdit(mod, command);
            if (result.Status != 200) return result;
            var data = JObject.Parse(Encoding.UTF8.GetString(result.Body));
            data["source"] = source;
            data["image"] = file;
            data["scale"] = scale;
            return BridgeResponse.Json(data);
        }
    }
}
