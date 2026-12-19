using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using Game.City;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Only fixed public members in Placemaker are resolved here. User input
        // is passed to the registry, recipe store and settings editor as data.
        private static class PmProjectApi
        {
            public static Type TypeOf(Assembly mod, string name) => mod.GetType("Placemaker." + name, true);

            public static object Read(object target, string name)
            {
                Type type = target as Type ?? target.GetType();
                object instance = target is Type ? null : target;
                FieldInfo field = type.GetField(name);
                if (field != null) return field.GetValue(instance);
                PropertyInfo property = type.GetProperty(name) ?? throw new MissingMemberException(type.FullName, name);
                return property.GetValue(instance);
            }

            public static string Text(object target, string name) => Read(target, name)?.ToString() ?? "";
            public static IEnumerable<object> Items(object target, string name) => ((IEnumerable)Read(target, name)).Cast<object>();
            public static void Set(object target, string name, object value) =>
                target.GetType().GetField(name).SetValue(target, value);

            public static object Call(object target, string name, params object[] args)
            {
                Type type = target as Type ?? target.GetType();
                MethodInfo method = type.GetMethods(BindingFlags.Public |
                    (target is Type ? BindingFlags.Static : BindingFlags.Instance))
                    .Single(m => m.Name == name && m.GetParameters().Length == args.Length);
                return method.Invoke(target is Type ? null : target, args);
            }

            public static object Generator(Assembly mod, string id) => Call(TypeOf(mod, "Core.GeneratorRegistry"), "Get", id);
            public static object Build(Assembly mod) => Read(TypeOf(mod, "Game.Services"), "Build");
            public static object Assets(Assembly mod) => Read(TypeOf(mod, "Game.Services"), "Assets");
        }

        internal sealed class PmProjectInput
        {
            public string Type, Recipe, Preset, Settings, Markers, Touches;
            public uint Seed = 1;
            public bool DryRun = true, AllowChanges;
            public SurfacePolygon.Point[] Points;

            public string Parse(BridgeRequest request)
            {
                foreach (string key in request.Query.Keys)
                {
                    switch (key)
                    {
                        case "type": case "recipe": case "preset": case "settings": case "markers": case "touches":
                        case "points": case "layers": case "picks": case "seed": case "dryRun": case "allowChanges":
                        case "parkStats":
                            break;
                        default: return $"unknown project option '{key}'";
                    }
                }
                request.Query.TryGetValue("type", out Type);
                request.Query.TryGetValue("recipe", out Recipe);
                request.Query.TryGetValue("preset", out Preset);
                request.Query.TryGetValue("settings", out Settings);
                request.Query.TryGetValue("markers", out Markers);
                request.Query.TryGetValue("touches", out Touches);
                if ((Type == null) == (Recipe == null) || string.IsNullOrWhiteSpace(Type ?? Recipe))
                    return "supply exactly one Placemaker type or recipe ID";
                if (Preset != null && string.IsNullOrWhiteSpace(Preset)) return "preset must be a nonempty ID";
                if (request.Query.TryGetValue("seed", out string raw)
                    && !uint.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out Seed))
                    return "seed must be an unsigned 32-bit integer";
                if (request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out DryRun))
                    return "dryRun must be true or false";
                if (request.Query.ContainsKey("allowChanges") && !request.TryGetBool("allowChanges", out AllowChanges))
                    return "allowChanges must be true or false";
                if (request.Query.ContainsKey("picks"))
                {
                    if (request.Query.ContainsKey("points") || Markers != null || Touches != null)
                        return "road picks cannot be combined with polygon points, markers or touches";
                    Points = Array.Empty<SurfacePolygon.Point>();
                    return null;
                }
                request.Query.TryGetValue("points", out string polygon);
                return SurfacePolygon.Parse(polygon, 0.01f, out Points);
            }
        }

        private static string[] PmProjectOptions(object control) => PmProjectApi.Items(control, "Options")
            .Where(o => !(bool)PmProjectApi.Read(o, "Retired")).Select(o => PmProjectApi.Text(o, "Value")).ToArray();

        private static IEnumerable<object> PmMarkerKinds(Assembly mod, object generator) =>
            ((IEnumerable)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.MarkerKinds"), "For", generator)).Cast<object>();

        private BridgeResponse PmProjectTypes(BridgeRequest request, Assembly mod)
        {
            bool platter = CanUsePlatter(mod);
            request.Query.TryGetValue("type", out string id);
            request.Query.TryGetValue("query", out string query);
            Type registry = PmProjectApi.TypeOf(mod, "Core.GeneratorRegistry");
            var types = new List<object>();
            foreach (object gen in PmProjectApi.Items(registry, "All"))
            {
                string key = PmProjectApi.Text(gen, "Id");
                if (!platter && key == "platter") continue;
                string label = PmProjectApi.Text(gen, "NameKey");
                if (id != null && id != key) continue;
                if (!string.IsNullOrEmpty(query) && key.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                    && label.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                string kind = PmProjectApi.Text(gen, "Kind");
                bool hidden = (bool)PmProjectApi.Call(registry, "IsHidden", gen);
                var controls = id == null ? null : PmProjectApi.Items(gen, "Controls")
                    .Where(c => platter || !PlatterControl(PmProjectApi.Text(c, "Id"))).Select(c => new
                {
                    id = PmProjectApi.Text(c, "Id"), kind = PmProjectApi.Text(c, "Kind"),
                    labelKey = PmProjectApi.Text(c, "LabelKey"), @default = PmProjectApi.Read(c, "Default"),
                    min = PmProjectApi.Read(c, "Min"), max = PmProjectApi.Read(c, "Max"), step = PmProjectApi.Read(c, "Step"),
                    unit = PmProjectApi.Text(c, "Unit"), choices = PmProjectOptions(c),
                    assetCategory = PmProjectApi.Text(c, "AssetCategory"),
                    visibleWhen = PmProjectApi.Text(c, "VisibleWhen"), enabledWhen = PmProjectApi.Text(c, "EnabledWhen")
                }).ToArray();
                types.Add(new
                {
                    id = key, labelKey = label, kind, hidden, standalone = kind == "Fill" && !hidden,
                    minArea = PmProjectApi.Read(gen, "MinArea"), maxArea = PmProjectApi.Read(gen, "MaxArea"),
                    features = id == null ? null : PmLayerFeatures(mod, gen),
                    accepts = PmProjectApi.Read(gen, "Accepts"), emits = PmProjectApi.Read(gen, "Emits"),
                    markerKinds = id == null ? null : PmMarkerKinds(mod, gen).Select(m => new
                    {
                        kind = PmProjectApi.Text(m, "Kind"), crosswalk = PmProjectApi.Read(m, "Crosswalk")
                    }).ToArray(),
                    presets = id == null ? null : PmProjectApi.Items(gen, "Presets").Select(p => PmProjectApi.Text(p, "Id")).ToArray(),
                    controls
                });
            }
            if (id != null && types.Count == 0) return BridgeResponse.Error(404, "unknown Placemaker generator");
            return BridgeResponse.Json(new { count = types.Count, types });
        }

        private BridgeResponse PlacemakerBuild(BridgeRequest request, Assembly mod)
        {
            if (request.Path == "/placemaker/types") return PmProjectTypes(request, mod);
            if (request.Path != "/build/placemaker/project" || request.Method != "POST")
                return BridgeResponse.Error(405, "Placemaker project requires POST");
            var input = new PmProjectInput();
            string problem = input.Parse(request);
            if (problem != null) return BridgeResponse.Error(400, problem);
            if ((input.Recipe == "platter" || input.Type == "platter") && !CanUsePlatter(mod))
                return BridgeResponse.Error(409, PlatterRequired);

            object recipe;
            if (input.Recipe != null)
            {
                object store = PlacemakerRecipeStore(mod);
                if (store == null) return BridgeResponse.Error(409, "Placemaker recipes are loading");
                recipe = PmProjectApi.Call(store, "Instantiate", input.Recipe, input.Seed);
                if (recipe == null) return BridgeResponse.Error(404, "unknown Placemaker recipe ID");
            }
            else
            {
                object generator = PmProjectApi.Generator(mod, input.Type);
                if (generator == null) return BridgeResponse.Error(404, "unknown Placemaker type ID");
                if (PmProjectApi.Text(generator, "Kind") != "Fill" ||
                    (bool)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.GeneratorRegistry"), "IsHidden", generator))
                    return BridgeResponse.Error(400, "choose a standalone fill generator or a complete Placemaker recipe");
                recipe = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Recipe"), "Single", generator, input.Seed);
            }
            object root = PmProjectApi.Read(recipe, "Root");
            if (request.Query.ContainsKey("seed")) PmProjectApi.Set(root, "Seed", input.Seed);
            if (input.Preset != null)
            {
                problem = PmApplyDesignPreset(mod, recipe, "0", input.Preset);
                if (problem != null) return BridgeResponse.Error(400, problem);
            }
            problem = PmProjectSettings(mod, recipe, input.Settings, out var applied);
            if (problem != null) return BridgeResponse.Error(400, problem);
            problem = PlacemakerLayers(request, mod, recipe, input.Seed);
            if (problem != null) return BridgeResponse.Error(400, problem);
            problem = PmParkOptions(request, mod, recipe);
            if (problem != null) return BridgeResponse.Error(400, problem);

            object shape = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Core.AreaShape"));
            var heights = World.GetOrCreateSystemManaged<Game.Simulation.TerrainSystem>().GetHeightData();
            var ring = new float3[input.Points.Length];
            for (int i = 0; i < ring.Length; i++)
            {
                ring[i] = new float3(input.Points[i].X, 0f, input.Points[i].Z);
                ring[i].y = Game.Simulation.TerrainUtils.SampleHeight(ref heights, ring[i]);
            }
            if (PmProjectSignedArea(ring) < 0) Array.Reverse(ring);
            PmProjectApi.Set(shape, "Ring", ring);
            problem = PlacemakerIntersection(request, mod, recipe, shape);
            if (problem != null) return BridgeResponse.Error(400, problem);
            problem = PmProjectMarkers(mod, recipe, ring, input.Markers, out var markers);
            if (problem != null) return BridgeResponse.Error(400, problem);
            return PmProjectPlan(mod, recipe, shape, input.DryRun, 0, applied,
                allowChanges: input.AllowChanges, markers: markers, touches: input.Touches);
        }

        private static double PmProjectSignedArea(float3[] ring)
        {
            double area = 0;
            for (int i = 0; i < ring.Length; i++)
            {
                float3 a = ring[i], b = ring[(i + 1) % ring.Length];
                area += (double)a.x * b.z - (double)b.x * a.z;
            }
            return area * 0.5;
        }

        internal static bool PmMarkerInput(JObject item, out string kind, out string path, out float2 point, out bool crosswalk)
        {
            kind = item["kind"]?.Type == JTokenType.String ? (string)item["kind"] : null;
            path = item["path"] == null ? "0" : item["path"].Type == JTokenType.String ? (string)item["path"] : null;
            point = default;
            crosswalk = false;
            if (string.IsNullOrWhiteSpace(kind) || !PmValidStep(path) ||
                item.Properties().Any(p => p.Name != "kind" && p.Name != "path" && p.Name != "x" && p.Name != "z" && p.Name != "crosswalk"))
                return false;
            if (item["crosswalk"] != null && item["crosswalk"].Type != JTokenType.Boolean) return false;
            crosswalk = (bool?)item["crosswalk"] ?? false;
            return PmTouchPoint(item, out point);
        }

        internal static bool PmTouchPoint(JObject item, out float2 point)
        {
            point = default;
            bool Coordinate(JToken token) => (token?.Type == JTokenType.Float || token?.Type == JTokenType.Integer)
                && Math.Abs((double)token) <= 7168;
            if (!Coordinate(item["x"]) || !Coordinate(item["z"])) return false;
            point = new float2((float)item["x"], (float)item["z"]);
            return true;
        }

        private static IEnumerable<(string path, object target)> PmTouchTargets(Assembly mod, object plan)
        {
            foreach (object layer in PmProjectApi.Items(plan, "Layers"))
            {
                var targets = PmProjectApi.Items(layer, "TouchTargets");
                string path = (string)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Touches"),
                    "StepOf", PmProjectApi.Text(layer, "StepPath"));
                foreach (object target in targets) yield return (path, target);
            }
        }

        // Match clickable edits against a real first pass. The selector and
        // arguments come from the native touch target, never a caller's payload.
        private static string PmTouches(Assembly mod, object recipe, object site, float2[] outline, object plan, string raw)
        {
            JArray edits;
            try { edits = JArray.Parse(raw, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }); }
            catch (JsonException) { return "touches must be an array of manual edits"; }
            if (edits.Count == 0 || edits.Count > 32) return "provide 1..32 manual edits";
            var touches = PmProjectApi.TypeOf(mod, "Core.Touches");
            var targets = PmTouchTargets(mod, plan).ToList();
            var used = new HashSet<object>();
            var height = (Func<float2, float>)PmProjectApi.Read(site, "HeightAt");
            var contains = PmProjectApi.TypeOf(mod, "Core.Geometry.Poly").GetMethod("Contains", new[] { typeof(float2[]), typeof(float2) });
            foreach (JToken token in edits)
            {
                if (!(token is JObject edit) || edit["kind"]?.Type != JTokenType.String ||
                    (edit["path"] != null && edit["path"].Type != JTokenType.String)) return "touches need kind and optional layer path";
                string kind = (string)edit["kind"], path = (string)edit["path"] ?? "0";
                if (!PmValidStep(path)) return "invalid touch layer path";
                object step = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipePaths"), "Resolve", recipe, path);
                if (step == null) return "unknown touch layer";
                object gen = PmProjectApi.Generator(mod, PmProjectApi.Text(step, "Layer"));
                if (gen == null || !PmProjectApi.Items(gen, "Controls").Any(c =>
                    PmProjectApi.Text(c, "Kind") == "Touches" && PmProjectOptions(c).Contains(kind)))
                    return $"unknown touch '{kind}' for step {path}";
                object list = PmProjectApi.Read(step, "Touches");
                var touchType = PmProjectApi.TypeOf(mod, "Core.HandTouch");
                int expected = edit["path"] == null ? 1 : 2;
                if (kind.StartsWith("line.", StringComparison.Ordinal))
                {
                    if (edit.Count != expected + 1 || !(edit["points"] is JArray line) || line.Count < 2 || line.Count > 32)
                        return "line touches require 2..32 points";
                    var points = new List<float2>();
                    foreach (var item in line)
                    {
                        if (!(item is JObject p) || p.Count != 2 || !PmTouchPoint(p, out float2 pos)
                            || !(bool)contains.Invoke(null, new object[] { outline, pos }))
                            return "each sketch point must lie inside the project boundary";
                        if (points.Count > 0 && math.distance(points.Last(), pos) < 0.1f) return "sketch points are too close";
                        points.Add(pos);
                    }
                    object arg = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.LineSketch"), "Encode", points);
                    float2 first = points[0];
                    var position = new float3(first.x, height(first), first.y);
                    ((IList)list).Add(Activator.CreateInstance(touchType, kind, position, float.NaN, arg));
                    continue;
                }
                if (edit.Count != expected + 2 || !PmTouchPoint(edit, out float2 at)
                    || kind == "junction.move" || kind == "block.pick")
                    return "use a point edit kind and x,z from a preview touch target";
                string group = (string)PmProjectApi.Call(touches, "GroupOf", kind);
                var nearest = targets.Where(pair => pair.path == path && PmProjectApi.Text(pair.target, "Group") == group)
                    .Select(pair => pair.target).OrderBy(t => math.distancesq(((float3)PmProjectApi.Read(t, "Center")).xz, at)).FirstOrDefault();
                if (nearest == null || math.distance(((float3)PmProjectApi.Read(nearest, "Center")).xz, at) > 1.6f || !used.Add(nearest))
                    return $"no unique {group} touch target within 1.6 m at step {path}";
                object touch = Activator.CreateInstance(touchType, kind, PmProjectApi.Read(nearest, "Center"), float.NaN,
                    PmProjectApi.Call(nearest, "ArgOf", kind));
                if (!(bool)PmProjectApi.Call(touches, "Toggle", list, touch, nearest, group == "grid", 1.6f))
                    return $"Placemaker refused '{kind}'";
            }
            return null;
        }

        private string PmProjectMarkers(Assembly mod, object recipe, float3[] ring, string raw, out List<object> markers)
        {
            markers = new List<object>();
            if (raw == null) return null;
            JArray values;
            try
            {
                values = JArray.Parse(raw, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            }
            catch (JsonException) { return "markers must be a JSON array of {kind,x,z} entries"; }
            if (values.Count > 64) return "at most 64 markers per project";
            object editor = PmProjectApi.Read(PlacemakerTool(mod), "Editor");
            MethodInfo closest = PmProjectApi.TypeOf(mod, "Core.Composer").GetMethod("ClosestSegment");
            foreach (var token in values)
            {
                if (!(token is JObject item) || !PmMarkerInput(item, out string kind, out string path, out float2 point, out bool crosswalk))
                    return "expected a marker kind and finite x,z with optional path and crosswalk";
                object step = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipePaths"), "Resolve", recipe, path);
                if (step == null) return $"unknown marker step '{path}'";
                object gen = PmProjectApi.Generator(mod, PmProjectApi.Text(step, "Layer"));
                object info = PmMarkerKinds(mod, gen).FirstOrDefault(m => PmProjectApi.Text(m, "Kind") == kind);
                if (info == null || (crosswalk && !(bool)PmProjectApi.Read(info, "Crosswalk")))
                    return $"unsupported marker or crossing '{kind}' for step {path}. Check this generator's markerKinds";

                object[] args = { ring, point, 0, 0f, 0f };
                if (!(bool)closest.Invoke(null, args) || (float)args[4] > 2f)
                    return $"marker '{kind}' must be within 2 meters of the polygon edge";
                int segment = (int)args[2];
                float t = (float)args[3];
                float3 pos = math.lerp(ring[segment], ring[(segment + 1) % ring.Length], t);
                object marker = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Core.EdgeMarker"));
                PmProjectApi.Set(marker, "Kind", crosswalk ? PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.MarkerVariants"),
                    "WithCrosswalk", kind, true) : kind);
                PmProjectApi.Set(marker, "RingSegment", segment);
                PmProjectApi.Set(marker, "RingT", t);
                PmProjectApi.Set(marker, "Position", pos);
                if (!(bool)PmProjectApi.Call(editor, "AddMarker", recipe, path, marker)) return $"Placemaker refused '{kind}'";
                markers.Add(new { path, kind, crosswalk, x = pos.x, z = pos.z, segment, t });
            }
            return null;
        }

        internal static object PmProjectValue(string kind, JToken token, double min, double max, string[] choices)
        {
            switch (kind)
            {
                case "Slider":
                    if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) return null;
                    double n = (double)token;
                    return double.IsInfinity(n) || double.IsNaN(n) || (max > min && (n < min || n > max)) ? null : (object)n;
                case "Toggle": return token.Type == JTokenType.Boolean ? (object)(bool)token : null;
                case "Choice":
                    return token.Type == JTokenType.String && (choices.Length == 0 || choices.Contains((string)token))
                        ? (string)token : null;
                case "Asset":
                case "Text": return token.Type == JTokenType.String && ((string)token).Length <= 1024 ? (string)token : null;
                case "AssetMulti":
                case "Arrangement":
                    return token is JArray list && list.All(item => item.Type == JTokenType.String) ? list.Values<string>().ToArray() : null;
                default: return null;
            }
        }

        private string PmProjectSettings(Assembly mod, object recipe, string rawSettingsJson, out Dictionary<string, object> applied,
            string path = "0")
        {
            applied = new Dictionary<string, object>(StringComparer.Ordinal);
            if (rawSettingsJson == null) return null;
            JObject settings;
            try
            {
                settings = JObject.Parse(rawSettingsJson, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                });
            }
            catch (JsonException) { return "settings must be a JSON object with unique control IDs"; }

            object root = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipePaths"), "Resolve", recipe, path);
            if (root == null) return $"unknown recipe step '{path}'";
            object gen = PmProjectApi.Generator(mod, PmProjectApi.Text(root, "Layer"));
            if (gen == null) return "unknown recipe generator";
            object editor = PmProjectApi.Read(PlacemakerTool(mod), "Editor");
            foreach (var setting in settings.Properties())
            {
                if (PlatterControl(setting.Name) && !CanUsePlatter(mod))
                    return PlatterRequired;
                object control = PmProjectApi.Items(gen, "Controls").FirstOrDefault(c => PmProjectApi.Text(c, "Id") == setting.Name);
                if (control == null) return $"unknown control '{setting.Name}'";
                string kind = PmProjectApi.Text(control, "Kind");
                object value = PmProjectValue(kind, setting.Value, (double)PmProjectApi.Read(control, "Min"),
                    (double)PmProjectApi.Read(control, "Max"), PmProjectOptions(control));
                if (value == null) return $"invalid or unsupported {kind} value for '{setting.Name}'";
                if (kind == "Asset" || kind == "AssetMulti")
                {
                    string category = PmProjectApi.Text(control, "AssetCategory");
                    var assets = ((IEnumerable)PmProjectApi.Call(PmProjectApi.Assets(mod), "Items", category)).Cast<object>();
                    foreach (string asset in value as string[] ?? new[] { (string)value })
                    {
                        if (asset.Length != 0 && !assets.Any(a => PmProjectApi.Text(a, "Id") == asset))
                            return $"unknown asset '{asset}' in '{category}'";
                    }
                }
                PmProjectApi.Call(editor, "SetValue", recipe, path, setting.Name, value, true);
                applied[setting.Name] = value;
            }
            var values = (IDictionary)PmProjectApi.Read(PmProjectApi.Read(root, "Settings"), "Values");
            foreach (var entry in applied)
            {
                if (!values.Contains(entry.Key) || !(bool)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.DesignEditor"),
                    "ValueEquals", values[entry.Key], entry.Value)) return $"linked controls changed '{entry.Key}'. Check the generator settings";
            }
            return null;
        }

        private int PmProjectClearing(Assembly mod, object plan, float2[] ring)
        {
            // Mirror Placemaker's own clipping and protected lots rather than
            // treating every plant or prop in the bounding box as removed.
            object zones = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Build.ClearZones"), "ForBuild", plan, ring);
            var rings = (List<float2[]>)PmProjectApi.Read(zones, "Rings");
            if (rings.Count == 0) return 0;
            float2 min = new float2(float.MaxValue), max = new float2(float.MinValue);
            foreach (float2[] polygon in rings)
            {
                foreach (float2 p in polygon)
                {
                    min = math.min(min, p);
                    max = math.max(max, p);
                }
            }
            Type rule = PmProjectApi.TypeOf(mod, "Game.Build.ClearRule");
            var desc = (EntityQueryDesc)PmProjectApi.Call(rule, "QueryDesc");
            using EntityQuery query = EntityManager.CreateEntityQuery(desc);
            var positions = new List<float2>();
            PmProjectApi.Call(rule, "Collect", EntityManager, World.GetOrCreateSystemManaged<Game.Objects.SearchSystem>(),
                query, min, max, rings, new List<Entity>(), positions);
            var contains = (Func<float2, bool>)Delegate.CreateDelegate(typeof(Func<float2, bool>), zones, "Contains");
            return positions.Count(contains);
        }

        internal static string PmProjectBlocker(bool errors, bool empty, bool affordable, bool stagedEdit,
            bool changes, bool allowChanges)
        {
            if (errors) return "Placemaker rejected the plan";
            if (empty) return "Placemaker produced an empty plan";
            if (!affordable) return "insufficient city funds";
            if (stagedEdit) return "Placemaker does not support replacing a staged project";
            if (changes && !allowChanges)
                return "review clearing, staging, buildings, zoning, paint, terrain, water and networks before setting allowChanges=true";
            return null;
        }

        private BridgeResponse PmProjectPlan(Assembly mod, object recipe, object shape, bool dryRun,
            int replaceGroup, object settingsEcho, string customName = "", bool allowChanges = false,
            List<object> markers = null, string touches = null)
        {
            var clock = Stopwatch.StartNew();
            if (!TryGetCity(out var city, out var error)) return error;
            object build = PmProjectApi.Build(mod);
            object tool = PlacemakerTool(mod);
            if ((bool)PmProjectApi.Read(build, "Busy") || GridToolsBusy() ||
                (!dryRun && (bool)PmProjectApi.Read(tool, "IsActive")))
                return BridgeResponse.Error(409, "another tool is busy. Check Placemaker job status");
            object root = PmProjectApi.Read(recipe, "Root");
            string type = PmProjectApi.Text(root, "Layer");
            bool usesPlatter = PmNeedsPlatter(root);
            if (usesPlatter && !CanUsePlatter(mod)) return BridgeResponse.Error(409, PlatterRequired);
            bool intersection = type == "intersection" || type == "intersectionProbe";
            if (intersection && replaceGroup > 0)
                return BridgeResponse.Error(409, "intersection edits require fresh picks. Inspect the current roads first");
            object picks = PmIntersectionSummary(mod, shape);
            object generator = PmProjectApi.Generator(mod, type);
            if (generator == null) return BridgeResponse.Error(404, "recipe generator unavailable");
            var ring = (float3[])PmProjectApi.Read(shape, "Ring");
            if (ring == null || ring.Length < 3 || ring.Any(p => !math.all(math.isfinite(p)) || math.cmax(math.abs(p.xz)) > 7168f))
                return BridgeResponse.Error(400, "invalid Placemaker boundary");
            double area = Math.Abs(PmProjectSignedArea(ring));
            float minimum = (float)PmProjectApi.Read(generator, "MinArea"), maximum = (float)PmProjectApi.Read(generator, "MaxArea");
            if (area < minimum || (maximum > 0 && area > maximum))
                return BridgeResponse.Error(400, $"area {area:0.##} m² is outside {type}'s range of {minimum} to {maximum} m²");

            var outline = ring.Select(p => p.xz).ToArray();
            object roads = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Game.Selection.RoadNetwork"),
                EntityManager, World.GetOrCreateSystemManaged<Game.Net.SearchSystem>());
            object collector = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Game.Selection.InsideCollector"), EntityManager, World, roads);
            object inside = PmProjectApi.Call(collector, "Collect", outline, false, replaceGroup);
            PmProjectApi.Set(shape, "Inside", inside);
            int buildings = PmProjectApi.Items(inside, "Buildings").Count();
            object capture = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Game.Preview.SiteCapture"), EntityManager, World);
            capture.GetType().GetProperty("IgnoreGroup").SetValue(capture, replaceGroup);
            if (replaceGroup == 0 && picks == null)
            {
                object nearby = PmProjectApi.Call(capture, "NetsAround", ring, 20f);
                PmProjectApi.Set(shape, "Attachments",
                    PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.AttachmentFinder"), "Find", ring, nearby));
            }
            object site = PmProjectApi.Call(capture, "Capture", shape, type == "roads" || type == "intersection");
            if (!(bool)PmProjectApi.Read(capture, "AssetsReady")) return BridgeResponse.Error(409, "asset catalog unavailable");
            object settings = PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Game.Tool.ToolRegistration"), "Settings");
            PmProjectApi.Set(site, "LayoutScale", (int)PmProjectApi.Read(settings, "LayoutSize") / 100f);
            PmProjectApi.Set(site, "EdgeMargin", PmProjectApi.Read(settings, "EdgeMargin"));
            object editor = PmProjectApi.Read(tool, "Editor");
            object missing = PmProjectApi.Call(editor, "FirstUnready", recipe, shape, site);
            if (missing != null)
                return BridgeResponse.Error(409, "Placemaker needs more input for step " + PmProjectApi.Text(missing, "StepPath")
                    + ": " + PmProjectApi.Text(missing, "ReasonKey") + " " + PmProjectApi.Text(missing, "NextStepKey")
                    + " " + PmProjectApi.Text(missing, "MarkerKind"));

            // Both passes share the same short cooperative budget. The captured
            // site can retain game references, so no background work outlives
            // this request and an expired plan can never reach Build.Start.
            const int planBudgetMs = 1200;
            if (clock.ElapsedMilliseconds >= planBudgetMs)
                return BridgeResponse.Error(503, "site capture timed out. Try a smaller area. No build submitted");
            object plan;
            using (var timeout = new CancellationTokenSource(Math.Max(1, planBudgetMs - (int)clock.ElapsedMilliseconds)))
            {
                try
                {
                    plan = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Composer"), "Compose",
                        recipe, shape, site, timeout.Token);
                    if (touches != null)
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        string issue = PmTouches(mod, recipe, site, outline, plan, touches);
                        if (issue != null) return BridgeResponse.Error(400, issue);
                        timeout.Token.ThrowIfCancellationRequested();
                        plan = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Composer"), "Compose",
                            recipe, shape, site, timeout.Token);
                    }
                }
                catch (Exception ex) when (ex.GetBaseException() is OperationCanceledException)
                {
                    return BridgeResponse.Error(503, "Placemaker plan timed out. Try a smaller area. No build submitted");
                }
                if (timeout.IsCancellationRequested || clock.ElapsedMilliseconds >= planBudgetMs)
                    return BridgeResponse.Error(503, "planning timed out. Try a smaller area. No build submitted");
            }
            PmProjectApi.Call(PmProjectApi.Assets(mod), "ResolveAutomatic", plan);
            object estimate = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Pricing"), "Of", plan, PmProjectApi.Read(site, "Assets"));
            double cost = (double)PmProjectApi.Read(estimate, "Cost");
            var money = EntityManager.GetComponentData<PlayerMoney>(city);
            bool affordable = !double.IsNaN(cost) && !double.IsInfinity(cost) && (money.m_Unlimited || money.money >= cost);
            bool staged = (bool)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Build.PlanWork"), "IsStaged", plan);
            bool empty = (bool)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.PlanVerdict"), "Empty", plan);
            var layers = PmProjectApi.Items(plan, "Layers").ToList();
            bool generated = layers.Any(layer => PmProjectApi.Read(layer, "Development") != null ||
                (PmProjectApi.Read(layer, "Developments") is ICollection plans && plans.Count > 0));
            bool? generatorAvailable = generated ? PmGeneratorAvailable(mod) : null;
            // Native rules can skip an enabled layer (for example when no
            // matching region was generated). Report what the planner used.
            var plannedLayers = layers.GroupBy(layer => PmProjectApi.Text(layer, "GeneratorId"))
                .Select(group => new { type = group.Key, count = group.Count() }).ToArray();
            var totals = new Dictionary<string, int>();
            foreach (string field in new[] { "Nets", "Buildings", "Objects", "Surfaces", "Areas", "Zoning", "Paint",
                "Ground", "Terraform", "WaterSources", "RemoveNets", "Decals", "DecalInstances" })
            {
                totals[field] = layers.Sum(layer => ((ICollection)PmProjectApi.Read(layer, field)).Count);
            }
            int clearCandidates = PmProjectClearing(mod, plan, outline);
            // A new driveway can split an existing street. Removing the group
            // removes the driveway but can leave that street split in two.
            bool changes = staged || intersection || totals["Nets"] > 0 || totals["Zoning"] > 0 || totals["Buildings"] > 0 ||
                clearCandidates > 0 || buildings > 0 || totals["Terraform"] > 0 ||
                totals["WaterSources"] > 0 || totals["RemoveNets"] > 0 || totals["Paint"] > 0;
            var issues = ((IEnumerable)PmProjectApi.Call(plan, "AllIssues")).Cast<object>().Select(issue => new
            {
                severity = PmProjectApi.Text(issue, "Severity"), key = PmProjectApi.Text(issue, "Key")
            }).OrderByDescending(item => item.severity == "Error").Take(30).ToArray();
            bool errors = (bool)PmProjectApi.Read(plan, "HasErrors");
            var touchTargets = PmTouchTargets(mod, plan).Take(64).Select(t =>
            {
                float3 p = (float3)PmProjectApi.Read(t.target, "Center");
                return new { t.path, group = PmProjectApi.Text(t.target, "Group"), x = p.x, z = p.z,
                    state = PmProjectApi.Text(t.target, "State"), touched = PmProjectApi.Text(t.target, "Touched") };
            }).ToArray();
            string blocked = PmProjectBlocker(errors, empty, affordable, replaceGroup > 0 && staged, changes, allowChanges);
            string lotIssue = PmPlatterPlan(mod, recipe, plan, out object platter);
            if (lotIssue != null) blocked = lotIssue;
            var parkStats = PmParkPreview(mod, recipe, plan, area);
            if (errors && issues.Length != 0) blocked += " (" + issues[0].key + ")";
            if (generatorAvailable == false)
                blocked = "Placemaker's building generator is unavailable. Check its Windows Node.js runtime (node.exe) and Generator/build.js";
            if (!dryRun && blocked != null) return BridgeResponse.Error(409, blocked);
            if (!dryRun)
            {
                if (clock.ElapsedMilliseconds >= planBudgetMs)
                    return BridgeResponse.Error(503, "planning deadline exceeded. No build submitted");
                object submission = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Game.BuildRequest"));
                PmProjectApi.Set(submission, "Recipe", recipe);
                PmProjectApi.Set(submission, "Area", shape);
                PmProjectApi.Set(submission, "Plan", plan);
                PmProjectApi.Set(submission, "ReplaceGroup", replaceGroup);
                PmProjectApi.Set(submission, "CustomName", customName ?? "");
                if (!(bool)PmProjectApi.Call(build, "Start", submission))
                    return BridgeResponse.Error(409, "Placemaker refused the build. Check its job status");
                if (generated) m_GeneratedBuildingsPending = true;
            }
            return BridgeResponse.Json(new
            {
                type, recipe = PmProjectApi.Text(recipe, "Id"), seed = PmProjectApi.Read(root, "Seed"),
                settings = settingsEcho, markers, picks, touchTargets, squareMeters = area, layers = layers.Count,
                plannedLayers, totals, issues, parkStats, platter, generated, generatorAvailable,
                staged, cost, upkeep = PmProjectApi.Read(estimate, "Upkeep"), affordable,
                removalWarning = staged ? "This staged project can leave standalone buildings or roads after group removal."
                    : totals["Nets"] > 0 ? "Connecting new networks can split streets. Removing the group may leave those splits."
                    : changes ? "Group removal may leave zoning, paint, terrain or network changes." : null,
                existingBuildings = buildings, clearCandidates, requiresAllowChanges = changes,
                dryRun, canBuild = blocked == null, blocked, submitted = !dryRun,
                note = dryRun ? "Planner preview only. Native placement validation occurs during the build."
                    : "Submitted to Placemaker. Inspect /placemaker/job for completion before saving."
            });
        }
    }
}
