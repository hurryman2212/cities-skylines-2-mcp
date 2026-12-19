using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private const string StudioImageType = "Game.Studio.StudioImages";
        private const int StudioImageMaxBytes = 16 * 1024 * 1024;
        private const int StudioImageChunk = 512 * 1024;

        internal static bool PmSafeImageFile(string file)
        {
            if (string.IsNullOrWhiteSpace(file) || file.Length > 160 || file != file.Trim() ||
                file.StartsWith(".", StringComparison.Ordinal) || file.IndexOfAny(new[] { '/', '\\', ':', '<', '>', '"', '|', '?', '*' }) >= 0 ||
                file.Any(char.IsControl)) return false;
            string ext = Path.GetExtension(file).ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg";
        }

        private static string[] PmBuiltinImages(Assembly mod) =>
            (string[])PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Core.Decals.Maker.BuiltinPictures"), "Names");

        private static IEnumerable<object> PmImageEntries(Assembly mod) =>
            PmProjectApi.Items(PmProjectApi.TypeOf(mod, StudioImageType), "Entries");

        // Unity entity indices can be reused after a reload. The Studio
        // record itself is replaced when a different city record is read.
        private object PmImageRecord(Assembly mod)
        {
            var type = PmProjectApi.TypeOf(mod, "Game.Studio.Place.StudioPlaceSystem");
            object system = World.GetExistingSystemManaged(type);
            return system == null ? null : type.GetProperty("Record", BindingFlags.Instance | BindingFlags.NonPublic
                | BindingFlags.Public)?.GetValue(system);
        }

        private static bool PmImageAvailable(Assembly mod, string file)
        {
            if (file == null) return false;
            if (file.StartsWith("pm:", StringComparison.Ordinal))
                return PmBuiltinImages(mod).Contains(file.Substring(3), StringComparer.Ordinal);
            if (!PmSafeImageFile(file)) return false;
            object item = PmImageEntries(mod).FirstOrDefault(e => PmProjectApi.Text(e, "File") == file);
            if (item == null || (int)PmProjectApi.Read(item, "State") != 2) return false;
            string dir = PmProjectApi.Text(PmProjectApi.TypeOf(mod, "Game.Studio.StudioFiles"), "Images");
            var info = new FileInfo(Path.Combine(dir, file));
            return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0 &&
                info.Length == (long)PmProjectApi.Read(item, "Size") &&
                info.LastWriteTimeUtc.Ticks == (long)PmProjectApi.Read(item, "Ticks");
        }

        private BridgeResponse PmListImages(BridgeRequest request, Assembly mod)
        {
            int limit = 50, offset = 0;
            if (request.Method != "GET" || request.Query.Keys.Any(k => k != "image" && k != "offset" && k != "limit") ||
                (request.Query.ContainsKey("offset") && (!request.TryGetInt("offset", out offset) || offset < 0)) ||
                (request.Query.ContainsKey("limit") && (!request.TryGetInt("limit", out limit) || limit < 1 || limit > 100)))
                return BridgeResponse.Error(400, "provide optional image, nonnegative offset and limit 1..100");
            request.Query.TryGetValue("image", out string wanted);
            Type images = PmProjectApi.TypeOf(mod, StudioImageType);
            PmProjectApi.Call(images, "Poll", false);
            var cityCopy = images.GetField("CityCopy")?.GetValue(null) as Func<string, byte[]>;
            var entries = PmImageEntries(mod).Where(e => PmSafeImageFile(PmProjectApi.Text(e, "File"))).ToList();
            var builtin = PmBuiltinImages(mod).Select(n => "pm:" + n).ToArray();
            var record = PmImageRecord(mod);
            var copies = record == null ? null : PmProjectApi.Read(record, "Pictures") as IDictionary<string, byte[]>;
            var local = new HashSet<string>(entries.Select(e => PmProjectApi.Text(e, "File")), StringComparer.OrdinalIgnoreCase);
            var missing = copies?.Keys.Where(k => PmSafeImageFile(k) && !local.Contains(k) &&
                (wanted == null || k == wanted)).ToArray() ?? Array.Empty<string>();
            if (wanted != null)
            {
                if (!PmSafeImageFile(wanted) && !builtin.Contains(wanted))
                    return BridgeResponse.Error(400, "expected a Studio image ID");
                entries.RemoveAll(e => PmProjectApi.Text(e, "File") != wanted);
                builtin = builtin.Where(key => key == wanted).ToArray();
            }
            var rows = entries.Select(e =>
            {
                string file = PmProjectApi.Text(e, "File");
                int state = (int)PmProjectApi.Read(e, "State");
                return (object)new
                {
                    image = file, builtIn = false, ready = state == 2, failed = state == 3,
                    width = PmProjectApi.Read(e, "W"), height = PmProjectApi.Read(e, "H"),
                    alpha = PmProjectApi.Read(e, "Alpha"), bytes = PmProjectApi.Read(e, "Size"),
                    cityCopyBytes = cityCopy?.Invoke(file)?.Length ?? 0,
                };
            }).Concat(missing.Select(file => (object)new
            {
                image = file, builtIn = false, ready = false, missingOriginal = true, cityCopyBytes = copies[file].Length,
            })).Concat(builtin.Select(id => (object)new { image = id, builtIn = true, ready = true }));
            return BridgeResponse.Json(new
            {
                total = entries.Count + missing.Length + builtin.Length, offset, images = rows.Skip(offset).Take(limit).ToArray(),
                note = "Use the exact image ID. A city copy is a reduced fallback, not a backup of the original file.",
            });
        }

        // Hold at most one bounded transfer per bridge. Only the final commit
        // can call the mod's importer. No caller-supplied path reaches the game.
        internal sealed class ImageUpload
        {
            internal readonly string Id = Guid.NewGuid().ToString("N");
            internal readonly byte[] Bytes;
            internal readonly bool DryRun;
            internal WeakReference Record;
            internal int Offset;
            internal DateTime Updated = DateTime.UtcNow;
            internal Task<string> Decode;
            internal readonly TaskCompletionSource<string> Copy = new TaskCompletionSource<string>();
            internal string Extension, File;
            internal int Width, Height;
            internal bool Started;

            internal ImageUpload(int length, bool dryRun)
            {
                Bytes = new byte[length];
                DryRun = dryRun;
            }

            internal string Append(int offset, string encoded)
            {
                if (offset != Offset || Offset == Bytes.Length || string.IsNullOrEmpty(encoded)
                    || encoded.Length > ((StudioImageChunk + 2) / 3) * 4) return "invalid image chunk length or offset";
                byte[] part;
                try { part = Convert.FromBase64String(encoded); }
                catch (FormatException) { return "invalid base64 image bytes"; }
                if (part.Length == 0 || part.Length > StudioImageChunk || part.Length > Bytes.Length - Offset)
                    return "image chunk exceeds declared size";
                Buffer.BlockCopy(part, 0, Bytes, Offset, part.Length);
                Offset += part.Length;
                return null;
            }

            internal string Validate(Type images)
            {
                string error = ValidateStudioImage(Bytes, out Extension, out Width, out Height);
                if (error != null) return error;
                // Studio supports worker decoding and queues Unity-only fallback
                // work for its own main thread. Never wait on it from UIUpdate.
                object decoded = PmProjectApi.Call(images, "DecodeBytes", Bytes);
                if (decoded == null || (int)PmProjectApi.Read(decoded, "Width") != Width ||
                    (int)PmProjectApi.Read(decoded, "Height") != Height)
                    return "Placemaker could not decode the supplied image at the declared size";
                File = PmImageName(Bytes, Extension);
                return null;
            }
        }

        private ImageUpload m_ImageUpload;

        private void ExpireStudioImages(bool active)
        {
            var now = DateTime.UtcNow;
            if (m_ImageUpload != null && (!active || (now - m_ImageUpload.Updated).TotalSeconds > 45))
                m_ImageUpload = null;
            if (m_PictureStamp != null && (!active || (now - m_PictureStamp.Created).TotalSeconds > 45))
                m_PictureStamp = null;
        }

        internal static string PmImageName(byte[] bytes, string extension)
        {
            using var digest = SHA256.Create();
            return "mcp-" + BitConverter.ToString(digest.ComputeHash(bytes), 0, 16)
                .Replace("-", "").ToLowerInvariant() + extension;
        }

        private static void PmCopyImage(Type images, ImageUpload upload)
        {
            string folder = Path.Combine(Path.GetTempPath(), "CS2MCP-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, upload.File);
            bool owned = false;
            void Finished(string file)
            {
                try { if (owned) File.Delete(path); Directory.Delete(folder); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                upload.Copy.TrySetResult(file);
            }
            try
            {
                Directory.CreateDirectory(folder);
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    owned = true;
                    stream.Write(upload.Bytes, 0, upload.Bytes.Length);
                }
                if (!(bool)PmProjectApi.Call(images, "Add", path, (Action<string>)Finished)) Finished(null);
            }
            catch
            {
                Finished(null);
                throw;
            }
        }

        internal static bool PmImageHeader(JObject data)
        {
            return data != null && data["length"]?.Type == JTokenType.Integer &&
                int.TryParse(data["length"].ToString(), out int length) && length > 0 && length <= StudioImageMaxBytes &&
                data["dryRun"]?.Type == JTokenType.Boolean && data["offset"]?.Type == JTokenType.Integer &&
                int.TryParse(data["offset"].ToString(), out int offset) && offset >= 0 && offset <= length &&
                (offset == 0 ? data["upload"] == null : data["upload"]?.Type == JTokenType.String) &&
                (offset == length ? data["data"] == null : data["data"]?.Type == JTokenType.String) &&
                data.Properties().All(p => p.Name == "upload" || p.Name == "offset" || p.Name == "data"
                    || p.Name == "length" || p.Name == "dryRun");
        }

        private BridgeResponse PmImportImage(BridgeRequest request, Assembly mod)
        {
            if (request.Method != "POST" || request.Query.Count != 0 || string.IsNullOrEmpty(request.Body))
                return BridgeResponse.Error(400, "send an image upload body by POST");
            JObject input;
            try { input = JObject.Parse(request.Body, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }); }
            catch (JsonException) { return BridgeResponse.Error(400, "expected a single image upload object"); }
            if (!PmImageHeader(input)) return BridgeResponse.Error(400, "invalid image upload, limit 16 MiB");
            int offset = (int)input["offset"], length = (int)input["length"];
            bool dryRun = (bool)input["dryRun"];
            var record = PmImageRecord(mod);
            if (record == null) return BridgeResponse.Error(409, "Studio is not ready for this city");
            var upload = m_ImageUpload;
            if (upload != null && (!ReferenceEquals(upload.Record.Target, record) ||
                (DateTime.UtcNow - upload.Updated).TotalSeconds > 45)) m_ImageUpload = upload = null;
            if (offset == 0)
            {
                if (upload != null) return BridgeResponse.Error(409, "another image upload is in progress");
                upload = new ImageUpload(length, dryRun) { Record = new WeakReference(record) };
            }
            else if (upload == null || upload.Id != (string)input["upload"] || length != upload.Bytes.Length || dryRun != upload.DryRun)
                return BridgeResponse.Error(409, "image transfer expired or mismatched");
            var images = PmProjectApi.TypeOf(mod, StudioImageType);
            if (offset < length)
            {
                string error = upload.Append(offset, (string)input["data"]);
                if (error != null) return BridgeResponse.Error(400, error);
                m_ImageUpload = upload;
                if (upload.Offset == length) upload.Decode = Task.Run(() => upload.Validate(images));
            }
            else if (upload.Decode == null) return BridgeResponse.Error(409, "incomplete image upload");
            upload.Updated = DateTime.UtcNow;
            BridgeResponse Pending() => BridgeResponse.Json(new { upload = upload.Id, offset = upload.Offset, pending = true });
            if (upload.Decode == null || !upload.Decode.IsCompleted) return Pending();
            if (upload.Decode.IsFaulted || upload.Decode.Result != null)
            {
                m_ImageUpload = null;
                return BridgeResponse.Error(400, upload.Decode.IsFaulted ? "image decoder unavailable" : upload.Decode.Result);
            }
            if (!dryRun)
            {
                if (!upload.Started)
                {
                    upload.Started = true;
                    try { PmCopyImage(images, upload); }
                    catch { m_ImageUpload = null; throw; }
                }
                if (!upload.Copy.Task.IsCompleted) return Pending();
                string file = upload.Copy.Task.Result;
                if (!PmSafeImageFile(file))
                {
                    m_ImageUpload = null;
                    return BridgeResponse.Error(409, "Placemaker could not copy the image to its library");
                }
                upload.File = file;
                PmProjectApi.Call(images, "Poll", false);
                object entry = PmImageEntries(mod).FirstOrDefault(e => PmProjectApi.Text(e, "File") == file);
                if (entry == null || (int)PmProjectApi.Read(entry, "State") < 2) return Pending();
                if (!PmImageAvailable(mod, file))
                {
                    m_ImageUpload = null;
                    return BridgeResponse.Error(409, "Studio could not verify the imported image. Check the image list");
                }
            }
            m_ImageUpload = null;
            return BridgeResponse.Json(new
            {
                pending = false, dryRun, imported = !dryRun, image = dryRun ? null : upload.File,
                width = upload.Width, height = upload.Height, bytes = length, format = upload.Extension.Substring(1),
                note = "Keep the original image. The city may store a reduced copy only.",
            });
        }
    }
}
