using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Limit cleanup to the exact library objects created by this bridge instance.
        private readonly Dictionary<string, (object Asset, string State)> m_MaterialCopies =
            new Dictionary<string, (object, string)>(StringComparer.Ordinal);
        private Unity.Entities.Entity m_MaterialCity;

        internal static class MaterialInput
        {
            public static bool Id(string id) => !string.IsNullOrEmpty(id) && id.Length <= 64
                && id.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');

            public static bool Name(string name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 48
                && !name.Any(char.IsControl) && name.IndexOfAny(new[] { '<', '>', '/', '\\', ':' }) < 0;

            public static bool Numeric(JToken value, double min, double max, bool whole = false)
            {
                if (value?.Type != JTokenType.Integer && value?.Type != JTokenType.Float) return false;
                double n = (double)value;
                return n >= min && n <= max && (!whole || n == Math.Truncate(n));
            }

            public static bool Only(JObject o, params string[] keys) => o.Properties().All(p => keys.Contains(p.Name));

            public static JObject Parse(string raw)
            {
                if (string.IsNullOrWhiteSpace(raw) || raw.Length > 65536) return null;
                using var reader = new JsonTextReader(new StringReader(raw)) { MaxDepth = 10, DateParseHandling = DateParseHandling.None };
                var data = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                return reader.Read() ? null : data;
            }

            public static bool Control(JObject control, JToken value, Func<string, bool> imageAvailable = null)
            {
                string text = value?.Type == JTokenType.String ? (string)value : null;
                switch ((string)control["widget"])
                {
                    case "image":
                        // Studio stores the exact image library key, never a file path.
                        if (imageAvailable == null || string.IsNullOrWhiteSpace(text) || text.Length > 255
                            || text.Any(char.IsControl) || text.IndexOfAny(new[] { '/', '\\' }) >= 0
                            || text == "." || text == "..") return false;
                        if (text.Contains(":") && !(text.StartsWith("pm:", StringComparison.Ordinal) && Id(text.Substring(3))))
                            return false;
                        return imageAvailable(text);
                    case "slider":
                    case "angle": return Numeric(value, (double)control["min"], (double)control["max"]);
                    case "toggle": return value?.Type == JTokenType.Boolean;
                    case "color": return text != null && text.Length == 7 && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit);
                    case "tiles":
                    case "seg": return text != null && control["options"] != null
                        && control["options"].Any(o => (string)o["id"] == text);
                    default: return false;
                }
            }

            public static string CheckValues(string kind, JObject values, JArray controls,
                Func<string, bool> imageAvailable, bool imagesOnly = false)
            {
                foreach (var control in controls.OfType<JObject>())
                {
                    string key = (string)control["id"];
                    if ((string)control["widget"] == "image" && !Control(control, values[key], imageAvailable))
                        return $"'{kind}' needs an available Studio image ID in values.{key}";
                }
                foreach (var p in values.Properties())
                {
                    var control = controls.OfType<JObject>().FirstOrDefault(c => (string)c["id"] == p.Name);
                    if ((string)control?["widget"] == "image") continue;
                    // StudioImages.PicturesOf falls back to the legacy "image" key.
                    // Do not allow it on a material whose schema has no such control.
                    if (p.Name == "image" || (!imagesOnly && (control == null || !Control(control, p.Value))))
                        return $"unknown or invalid {kind} control '{p.Name}'";
                }
                return null;
            }

            public static string Blend(JObject values, Func<string, bool> paint, Func<string, bool> foliage)
            {
                // Placemaker's native BlendSpec keys use 1-based layer numbers.
                int n = 0;
                while (n < 6 && values["m" + (n + 1)] != null) n++;
                if (n == 0) return "a blend needs a plain material in m1";
                foreach (var p in values.Properties())
                {
                    if (p.Name.Length != 2 || p.Name[1] < '1' || p.Name[1] > '0' + n)
                        return "blend layers must be consecutive, from 1 to 6";
                    var v = p.Value;
                    bool valid = p.Name[0] switch
                    {
                        'm' => v.Type == JTokenType.String && Id((string)v) && paint((string)v),
                        's' => Numeric(v, 0, 100, true),
                        'f' => Numeric(v, 0, 89, true),
                        't' => Numeric(v, 1, 90, true),
                        'e' => Numeric(v, 0, 30, true),
                        'z' => Numeric(v, 0, 64, true),
                        'g' => v is JArray a && a.Count <= 6 && a.All(item =>
                            item is JObject o && Only(o, "a", "d", "c") && o["a"]?.Type == JTokenType.String
                            && ((string)o["a"]).Length <= 160 && foliage((string)o["a"])
                            && Numeric(o["d"], 0.1, 100) && Numeric(o["c"], 0, 100, true)),
                        _ => false,
                    };
                    if (!valid) return $"invalid blend field or missing library dependency '{p.Name}'";
                }
                for (int i = 1; i <= n; i++)
                    if (((int?)values["f" + i] ?? 0) >= ((int?)values["t" + i] ?? 90))
                        return "each blend layer's lower slope must be below its upper slope";
                return null;
            }

            public static string Header(JObject def)
            {
                if (!Only(def, "format", "kind", "name", "seed", "values", "layers")
                    || def["kind"]?.Type != JTokenType.String || !Id((string)def["kind"])
                    || def["name"]?.Type != JTokenType.String || !Name((string)def["name"])
                    || !Numeric(def["seed"], int.MinValue, int.MaxValue, true) || !(def["values"] is JObject))
                    return "expected a portable Studio definition with kind, name (1 to 48 characters), seed and values";
                bool decal = (string)def["kind"] == "decal";
                int format = decal ? 1 : 3;
                if (!Numeric(def["format"], format, format, true)) return "expected format 1 for decals or 3 for paints and blends";
                if (!decal) return def["layers"] == null ? null : "only decals accept layers";
                if (!(def["layers"] is JArray layers) || layers.Count < 1 || layers.Count > 8)
                    return "decals require 1 to 8 layers";
                foreach (var item in layers)
                    if (!(item is JObject l) || !Only(l, "kind", "values", "visible")
                        || l["kind"]?.Type != JTokenType.String || !Id((string)l["kind"]) || !(l["values"] is JObject)
                        || (l["visible"] != null && l["visible"].Type != JTokenType.Boolean))
                        return "a decal layer needs kind, values and optional boolean visible";
                return null;
            }
        }

        private sealed class MaterialLibrary
        {
            public readonly object Library;
            public readonly object Kinds;
            public readonly Assembly Mod;
            public readonly HashSet<string> Images = new HashSet<string>(StringComparer.Ordinal);
            public MaterialLibrary(Assembly mod)
            {
                Mod = mod;
                Library = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Game.Studio.StudioLibrary"), "Ensure");
                Kinds = PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Core.Studio.StudioKinds"), "Current");
            }

            public object Find(string id) => PmProjectApi.Call(Library, "Paint", id) ?? PmProjectApi.Call(Library, "Decal", id);

            public object Spec(string kind, bool layer = false)
            {
                if (!MaterialInput.Id(kind)) return null;
                return !layer && kind == "decal" ? PmProjectApi.Read(Kinds, "DecalShape")
                    : PmProjectApi.Call(Kinds, layer ? "Layer" : "Paint", kind);
            }

            public JArray Controls(object spec, object values = null)
            {
                if (values == null) values = Activator.CreateInstance(PmProjectApi.TypeOf(Mod, "Core.Studio.StudioValues"));
                return JArray.Parse(PmProjectApi.Call(spec, "ControlsJson", values, null).ToString());
            }

            private bool ImageAvailable(string file)
            {
                if (Images.Contains(file)) return true;
                if (!PmImageAvailable(Mod, file)) return false;
                Images.Add(file);
                return true;
            }

            public string Validate(string kind, JObject values, bool layer = false, bool imagesOnly = false)
            {
                var spec = Spec(kind, layer);
                if (spec == null) return "unknown Studio kind: " + kind;
                return MaterialInput.CheckValues(kind, values, Controls(spec), ImageAvailable, imagesOnly);
            }

            public bool BlendPaint(string id)
            {
                if (!(bool)PmProjectApi.Call(Library, "CanBePart", id)) return false;
                var paint = Export(Find(id));
                return Validate((string)paint["kind"], (JObject)paint["values"], imagesOnly: true) == null;
            }

            public static JObject Export(object asset)
            {
                var native = JObject.Parse(PmProjectApi.Call(asset, "ToJson").ToString());
                var portable = new JObject
                {
                    ["format"] = native["format"], ["name"] = native["name"],
                    ["kind"] = native["kind"] ?? "decal", ["seed"] = native["seed"], ["values"] = native["values"],
                };
                if (native["layers"] != null) portable["layers"] = native["layers"];
                return portable;
            }

            public object Save(JObject portable, object edit)
            {
                var native = (JObject)portable.DeepClone();
                if ((string)native["kind"] == "decal") native.Remove("kind");
                native["id"] = edit == null ? "pasted" : PmProjectApi.Text(edit, "Id");
                object json = PmProjectApi.Call(PmProjectApi.TypeOf(Mod, "Core.Tool.JsonValue"), "Parse", native.ToString(Formatting.None));
                if (edit == null)
                {
                    // Import allocates a fresh library ID even when cloning.
                    string id = (string)PmProjectApi.Call(Library, "Import", json);
                    return id == null ? null : Find(id);
                }
                Type type = edit.GetType();
                object snapshot = PmProjectApi.Call(type, "FromJson", json, true);
                if (snapshot == null) return null;
                Library.GetType().GetMethod("Restore", new[] { type }).Invoke(Library, new[] { snapshot });
                return Find(PmProjectApi.Text(edit, "Id"));
            }
        }

        private BridgeResponse PlacemakerMaterial(BridgeRequest request, Assembly mod)
        {
            bool write = request.Path == "/build/placemaker/material";
            if ((!write && request.Path != "/placemaker/material") || request.Method != (write ? "POST" : "GET"))
                return BridgeResponse.Error(405, "use GET /placemaker/material or POST /build/placemaker/material");
            var studio = new MaterialLibrary(mod);
            if (studio.Library == null || !(bool)PmProjectApi.Read(studio.Library, "IsLoaded"))
                return BridgeResponse.Error(503, "Studio library unavailable");
            if (!write) return ReadMaterial(request, studio);
            JObject args;
            try { args = MaterialInput.Parse(request.Body); }
            catch (JsonException) { args = null; }
            if (request.Query.Count > 0 || args == null || args["action"]?.Type != JTokenType.String
                || (args["dryRun"] != null && args["dryRun"].Type != JTokenType.Boolean))
                return BridgeResponse.Error(400, "expected a JSON body with action and optional boolean dryRun");
            if (!TryGetCity(out var city, out var error)) return error;
            if (m_MaterialCity != city)
            {
                m_MaterialCopies.Clear();
                m_MaterialCity = city;
            }
            return ChangeMaterial(studio, args);
        }

        private static bool CustomMaterial(MaterialLibrary studio, object asset, string id) =>
            (bool)PmProjectApi.Read(asset, "Mine") && !(bool)PmProjectApi.Call(studio.Library, "CityOnly", id)
            && !(bool)PmProjectApi.Call(studio.Library.GetType(), "TypeId", id);

        private BridgeResponse ReadMaterial(BridgeRequest request, MaterialLibrary studio)
        {
            var q = request.Query;
            if (q.Count == 0)
            {
                string[] Kinds(string field) => PmProjectApi.Items(studio.Kinds, field)
                    .Select(s => PmProjectApi.Text(s, "Id")).ToArray();
                return BridgeResponse.Json(new { paintKinds = Kinds("PaintKinds"), decalLayers = Kinds("LayerKinds"),
                    otherKinds = new[] { "decal", "blend" } });
            }
            if (q.Count != 1 || !q.Keys.All(k => k == "kind" || k == "layer" || k == "id") || !MaterialInput.Id(q.Values.First()))
                return BridgeResponse.Error(400, "supply one kind, layer or material id");
            q.TryGetValue("id", out string id);
            object asset = id == null ? null : studio.Find(id);
            if (id != null && asset == null) return BridgeResponse.Error(404, "unknown Studio material");
            JObject definition = asset == null ? null : MaterialLibrary.Export(asset);
            string kind = (string)definition?["kind"] ?? q.Values.First();
            bool blend = kind == "blend" && !q.ContainsKey("layer");
            object spec = blend ? null : studio.Spec(kind, q.ContainsKey("layer"));
            if (!blend && spec == null) return BridgeResponse.Error(400, "unknown Studio kind");
            if (definition != null && blend)
            {
                // A blend can reference a picture paint without having any image
                // controls of its own. Surface those dependencies on export too.
                if (definition["values"]["image"] != null)
                    return BridgeResponse.Error(409, "a blend must reference picture paints by material ID");
                for (int i = 1; i <= 6; i++)
                {
                    string paintId = (string)definition["values"]["m" + i];
                    if (string.IsNullOrEmpty(paintId) || paintId == "ground") continue;
                    object paint = MaterialInput.Id(paintId) ? PmProjectApi.Call(studio.Library, "Paint", paintId) : null;
                    if (paint == null || PmProjectApi.Text(paint, "Kind") == "blend") continue;
                    var paintDef = MaterialLibrary.Export(paint);
                    string error = studio.Validate((string)paintDef["kind"], (JObject)paintDef["values"], imagesOnly: true);
                    if (error != null) return BridgeResponse.Error(409, error);
                }
            }
            else if (definition != null)
            {
                string problem = studio.Validate(kind, (JObject)definition["values"], imagesOnly: true);
                if (problem == null && definition["layers"] is JArray layers)
                    foreach (var l in layers)
                    {
                        problem = studio.Validate((string)l["kind"], (JObject)l["values"], layer: true, imagesOnly: true);
                        if (problem != null) break;
                    }
                if (problem != null) return BridgeResponse.Error(409, problem);
            }
            return BridgeResponse.Json(new
            {
                id, kind, definition, images = studio.Images,
                version = asset == null ? null : (int?)PmProjectApi.Read(asset, "Version"),
                editable = asset != null && CustomMaterial(studio, asset, id),
                controls = blend ? null : studio.Controls(spec, asset == null ? null : PmProjectApi.Read(asset, "Values")),
                note = blend ? "Layers 1..6 use m1 (plain paint ID), s1 strength 0..100, f1/t1 slopes 0..90, e1 fade 0..30, z1 patch 0..64, g1 foliage [{a,d,c}]. Number subsequent layers consecutively."
                    : kind == "picture" || studio.Images.Count > 0 ? "Use values.image with the exact Studio image ID. Portable definitions reference images by ID. Import the images separately before reusing the definition."
                    : kind == "decal" ? "Decals need 1..8 layers. Keep a portable copy because Placemaker 2.0 may not reload the design on restart."
                    : "Use exported definition for import. Edit requires a custom material and its current version.",
            });
        }

        internal static bool MaterialArguments(JObject args)
        {
            bool fields = (string)args["action"] switch
            {
                "create" => MaterialInput.Only(args, "action", "dryRun", "kind", "name", "values", "layers")
                    && args["kind"]?.Type == JTokenType.String && args["name"]?.Type == JTokenType.String,
                "import" => MaterialInput.Only(args, "action", "dryRun", "definition") && args["definition"] is JObject,
                "clone" => MaterialInput.Only(args, "action", "dryRun", "id", "name", "values", "layers") && args["id"] != null,
                "edit" => MaterialInput.Only(args, "action", "dryRun", "id", "expectedVersion", "name", "values", "layers")
                    && args["id"] != null && MaterialInput.Numeric(args["expectedVersion"], 0, int.MaxValue, true)
                    && (args["name"] != null || args["values"] != null || args["layers"] != null),
                "cleanup" => MaterialInput.Only(args, "action", "dryRun", "id", "expectedVersion")
                    && args["id"] != null && MaterialInput.Numeric(args["expectedVersion"], 0, int.MaxValue, true),
                _ => false,
            };
            return fields && (args["id"] == null || (args["id"].Type == JTokenType.String && MaterialInput.Id((string)args["id"])))
                && (args["values"] == null || args["values"] is JObject)
                && (args["name"] == null || args["name"].Type == JTokenType.String);
        }

        private BridgeResponse ChangeMaterial(MaterialLibrary studio, JObject args)
        {
            if (!MaterialArguments(args)) return BridgeResponse.Error(400, "missing or unexpected fields for the requested Studio action");
            string action = (string)args["action"];
            string id = (string)args["id"];
            bool dryRun = (bool?)args["dryRun"] ?? true;
            object source = id == null ? null : studio.Find(id);
            if (id != null && source == null) return BridgeResponse.Error(404, "unknown material");
            if (action == "edit" || action == "cleanup")
            {
                if (!CustomMaterial(studio, source, id))
                    return BridgeResponse.Error(409, "clone the material first; only custom library materials can be changed");
                if ((int)args["expectedVersion"] != (int)PmProjectApi.Read(source, "Version"))
                    return BridgeResponse.Error(409, "material version changed; read its current definition first");
                if (action == "cleanup") return CleanupMaterial(studio, source, id, dryRun);
            }

            var def = source != null ? MaterialLibrary.Export(source) : (JObject)args["definition"] ?? new JObject
            {
                ["kind"] = args["kind"], ["format"] = (string)args["kind"] == "decal" ? 1 : 3,
                ["seed"] = 1, ["values"] = new JObject(),
            };
            if (args["name"] != null) def["name"] = args["name"];
            if (args["layers"] != null) def["layers"] = args["layers"];
            if (args["values"] is JObject changes)
                foreach (var p in changes.Properties()) def["values"][p.Name] = p.Value;
            string problem = MaterialInput.Header(def);
            if (problem != null) return BridgeResponse.Error(400, problem);
            string kind = (string)def["kind"];
            var values = (JObject)def["values"];
            if (kind == "blend")
            {
                bool Plant(string asset) => PmProjectApi.Call(PmProjectApi.TypeOf(studio.Mod, "Game.Studio.Foliage.FoliageCatalog"),
                    "Find", World, asset) != null;
                problem = MaterialInput.Blend(values, studio.BlendPaint, Plant);
            }
            else
            {
                problem = studio.Validate(kind, values);
                if (kind == "decal" && problem == null)
                    foreach (var layer in def["layers"])
                    {
                        problem = studio.Validate((string)layer["kind"], (JObject)layer["values"], true);
                        if (problem != null) break;
                    }
            }
            if (problem != null) return BridgeResponse.Error(400, problem);
            if (dryRun) return BridgeResponse.Json(new { action, dryRun, valid = true, id, definition = def, images = studio.Images });
            object saved = studio.Save(def, action == "edit" ? source : null);
            if (saved == null) return BridgeResponse.Error(500, "Studio did not return a material. Inspect the library before retrying.");
            string savedId = PmProjectApi.Text(saved, "Id");
            var result = MaterialLibrary.Export(saved);
            if (action != "edit" || (m_MaterialCopies.TryGetValue(savedId, out var copy) && ReferenceEquals(copy.Asset, saved)))
                m_MaterialCopies[savedId] = (saved, result.ToString(Formatting.None));
            return BridgeResponse.Json(new
            {
                action, dryRun, id = savedId, version = PmProjectApi.Read(saved, "Version"), definition = result, images = studio.Images,
                note = kind == "decal" ? "Keep the exported definition for reuse after a restart."
                    : "Studio updated the shared library. Disk persistence is asynchronous.",
            });
        }

        private BridgeResponse CleanupMaterial(MaterialLibrary studio, object asset, string id, bool dryRun)
        {
            if (!m_MaterialCopies.TryGetValue(id, out var copy) || !ReferenceEquals(copy.Asset, asset)
                || copy.State != MaterialLibrary.Export(asset).ToString(Formatting.None))
                return BridgeResponse.Error(409, "cleanup requires an unchanged material created by this bridge session");
            object tool = PlacemakerTool(studio.Mod);
            var uses = tool.GetType().GetMethod("StudioCityUses", BindingFlags.NonPublic | BindingFlags.Instance);
            var layer = World.GetExistingSystemManaged(PmProjectApi.TypeOf(studio.Mod, "Game.Studio.StudioLayerSystem"));
            if (uses == null || layer == null || StudioProperty<bool>(layer, "Stroking") || StudioProperty<bool>(layer, "Decoding")
                || StudioProperty<int>(layer, "OpsPending") != 0 || StudioProperty<bool>(layer, "RoadsBusy")
                || (bool)uses.Invoke(tool, new object[] { id }) || PmProjectApi.Call(studio.Library, "BlendWith", id) != null)
                return BridgeResponse.Error(409, "material in use or Studio is busy; cleanup declined");
            if (!dryRun)
            {
                if (!(bool)PmProjectApi.Call(studio.Library, "Delete", id, false))
                    return BridgeResponse.Error(409, "Studio refused cleanup");
                m_MaterialCopies.Remove(id);
            }
            return BridgeResponse.Json(new { action = "cleanup", dryRun, id, removed = !dryRun });
        }
    }
}
