using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        internal static bool EditorRules(JObject rules)
        {
            if (rules == null || rules.Count == 0) return false;
            foreach (var p in rules.Properties())
            {
                bool valid = p.Name switch
                {
                    "roads" or "paths" or "bikes" or "tracks" or "water" or "buildings" or "lots" or "builds"
                        or "stayInBlock" or "anything" or "drawClip" or "zoned" or "allZoned" or "emptyZones" =>
                        p.Value.Type == JTokenType.Boolean,
                    "gap" => MaterialInput.Numeric(p.Value, 0, 40),
                    "reach" => MaterialInput.Numeric(p.Value, 20, 1500),
                    "snap" => MaterialInput.Numeric(p.Value, 0, 20),
                    "smoothing" => MaterialInput.Numeric(p.Value, 0, 6, true),
                    "zoning" => MaterialInput.Numeric(p.Value, 0, 3, true),
                    "walls" => p.Value is JObject walls && walls.Count > 0 &&
                        MaterialInput.Only(walls, "roads", "paths", "bikes", "tracks", "water", "lots", "zoned") &&
                        walls.Properties().All(w => w.Value.Type == JTokenType.Boolean),
                    _ => false,
                };
                if (!valid) return false;
            }
            return true;
        }

        private Action EditorSelection(EditorInput input, Assembly mod, object tool)
        {
            void Call(string method, params object[] args) => PmProjectApi.Call(tool, method, args);
            void AreaOnly()
            {
                if ((bool)PmProjectApi.Read(tool, "StudioMode") || (bool)PmProjectApi.Read(tool, "PickLand"))
                    throw new InvalidOperationException("select an area recipe and leave Studio first");
            }
            switch (input.Action)
            {
                case "areaMode":
                    string selection = input.Choice("mode", "draw", "paint", "block", "blockPaint", "perimeter");
                    object mode = Enum.Parse(PmProjectApi.TypeOf(mod, "Core.Tool.SelectionMode"), selection, true);
                    return () => Call("SetAreaMode", mode);
                case "brush":
                    bool square = input.Choice("shape", "square", "round") == "square";
                    float size = input.Number("size", 1, 100);
                    float angle = input.Number("angle", -360, 360);
                    return () => Call("SetBrush", square, size, angle, false);
                case "brushRules":
                    if (!(input.Take("rules") is JObject data) || !EditorRules(data))
                        throw new ArgumentException("invalid brush rule ID, value or range");
                    object rules = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.UiModels"), "ParseBrushRules",
                        data.ToString(Formatting.None), PmProjectApi.Read(tool, "BrushRules"));
                    return () => Call("SetBrushRules", rules);
                case "resetBrushRules": return () => Call("ResetBrushRules");
                case "clearArea": return () => Call("ClearArea");
                case "selectBlock":
                    AreaOnly();
                    float2 center = input.Position();
                    return () =>
                    {
                        object[] args = { center, null };
                        if (!(bool)PmProjectApi.Call(tool, "SuiteSelectBlockAt", args))
                            throw new InvalidOperationException((string)args[1] ?? "no closed road block");
                    };
                case "outline":
                case "paint":
                    AreaOnly();
                    bool outline = input.Action == "outline";
                    if (!(input.Take("points") is JArray points) || points.Count < (outline ? 3 : 1) || points.Count > 64)
                        throw new ArgumentException("expected up to 64 world points");
                    var path = new float3[points.Count];
                    for (int i = 0; i < path.Length; i++)
                    {
                        if (!(points[i] is JObject p) || p.Count != 2 || !PmTouchPoint(p, out float2 pos))
                            throw new ArgumentException("invalid world point");
                        path[i] = new float3(pos.x, 0f, pos.y);
                    }
                    if (outline)
                    {
                        string problem = SurfacePolygon.Parse(string.Join(";", path.Select(p =>
                            FormattableString.Invariant($"{p.x:R},{p.z:R}"))), 0.01f, out _);
                        if (problem != null) throw new ArgumentException(problem);
                        return () =>
                        {
                            object[] args = { path, null };
                            if (!(bool)PmProjectApi.Call(tool, "SuiteDrawOutline", args))
                                throw new InvalidOperationException((string)args[1] ?? "outline rejected");
                        };
                    }
                    bool erase = input.Flag("erase", false);
                    if (path.Any(p => math.cmax(math.abs(p - path[0])) > 512f))
                        throw new ArgumentException("split the stroke into spans of at most 512 metres");
                    return () => EditorPaint(tool, mod, path, erase);
                case "addEntrance":
                    float2 marker = input.Position();
                    return () =>
                    {
                        object[] args = { marker, null };
                        if (PmProjectApi.Call(tool, "SuiteAddMarker", args) == null)
                            throw new InvalidOperationException((string)args[1] ?? "entrance rejected");
                    };
                case "manageGroup":
                case "editGroup":
                    int group = input.Integer("group", 1, int.MaxValue);
                    string record = input.Text("record");
                    object registry = PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Game.Services"), "Groups");
                    if (!PmGroupRecord(registry, group, out var live)
                        || record != PmGroupId(live)) throw new InvalidOperationException("refresh the group record");
                    if (input.Action == "manageGroup") return () => Call("ManageGroup", group);
                    if (PmGroupCall<bool>(registry, "HasMissingAssets", group))
                        throw new InvalidOperationException("restore the group's missing assets first");
                    object receipt = PmGroupCall<object>(registry, "GetReceipt", group);
                    if (receipt == null || PmProjectApi.Read(receipt, "Recipe") == null ||
                        !(PmProjectApi.Read(receipt, "Area") is object area) ||
                        !(PmProjectApi.Read(area, "Ring") is float3[] ring) || ring.Length < 3)
                        throw new InvalidOperationException("group has no editable design");
                    return EditorVisibleGroup(tool, group);
                case "recipe":
                    string id = input.Text("id");
                    var store = PlacemakerRecipeStore(mod);
                    var found = PmProjectApi.Call(store, "Find", id);
                    if (found == null) throw new ArgumentException("unknown recipe");
                    var root = PmProjectApi.Read(PmProjectApi.Read(found, "Recipe"), "Root");
                    if (PmNeedsPlatter(root) && !CanUsePlatter(mod)) throw new InvalidOperationException(PlatterRequired);
                    return () => Call("SelectRecipe", id);
                default: return EditorDesign(input, mod, tool);
            }
        }

        // Run only the selection brush handler. No OS events, input queue,
        // global input overrides or interactions with other game tools.
        private static void EditorPaint(object tool, Assembly mod, float3[] points, bool erase)
        {
            bool constrained = PmProjectApi.Text(tool, "Mode") == "BlockPaint";
            if (!constrained && PmProjectApi.Text(tool, "Mode") != "Paint")
                PmProjectApi.Call(tool, "SetAreaMode", Enum.Parse(PmProjectApi.TypeOf(mod, "Core.Tool.SelectionMode"), "Paint"));
            EditorStroke(tool, constrained ? "UpdateBlockPaint" : "UpdatePaint", points, erase);
        }

        private const BindingFlags EditorPrivate = BindingFlags.Instance | BindingFlags.NonPublic;

        // Placemaker 2.0 hides every member synchronously on entry to an
        // edit. Adding Hidden while the bridge is processing requests can
        // crash Burst. Set the planning exclusion first so EditGroup takes
        // the already-selected path. No component changes or hidden members
        // are needed. Closing or finishing the edit resets the exclusion.
        internal static Action EditorVisibleGroup(object tool, int group)
        {
            var type = tool.GetType();
            var editing = type.GetField("_editingGroup", EditorPrivate);
            var version = type.GetField("_siteShapeVersion", EditorPrivate);
            object site = type.GetField("_site", EditorPrivate)?.GetValue(tool);
            var ignore = site?.GetType().GetProperty("IgnoreGroup");
            var hidden = type.GetField("_hiddenByEdit", EditorPrivate)?.GetValue(tool) as System.Collections.ICollection;
            if (group <= 0 || editing?.FieldType != typeof(int) || version?.FieldType != typeof(int)
                || ignore?.PropertyType != typeof(int) || !ignore.CanWrite || hidden?.Count != 0
                || (int)editing.GetValue(tool) != 0 || (int)ignore.GetValue(site) != 0)
                throw new InvalidOperationException("finish the active edit or use the group planner");
            return () =>
            {
                try
                {
                    ignore.SetValue(site, group);
                    version.SetValue(tool, -1);
                    editing.SetValue(tool, group);
                    PmProjectApi.Call(tool, "EditGroup", group);
                }
                catch
                {
                    editing.SetValue(tool, 0);
                    ignore.SetValue(site, 0);
                    throw;
                }
            };
        }

        private static void EditorStroke(object tool, string handler, float3[] points, bool erase = false,
            Unity.Entities.Entity node = default)
        {
            var frame = tool.GetType().GetField("_in", EditorPrivate);
            var update = tool.GetType().GetMethod(handler, EditorPrivate);
            if (update == null || frame == null) throw new InvalidOperationException("unsupported selection tool");
            object old = frame.GetValue(tool);
            try
            {
                for (int i = 0; i <= points.Length; i++)
                {
                    object sample = Activator.CreateInstance(frame.FieldType);
                    var p = points[Math.Min(i, points.Length - 1)];
                    p.y = (float)PmProjectApi.Call(tool, "GroundAt", p.xz);
                    PmProjectApi.Set(sample, "HasHit", true);
                    if (node != default) PmProjectApi.Set(sample, "HitEntity", node);
                    PmProjectApi.Set(sample, "Hit", p);
                    PmProjectApi.Set(sample, "OverWorld", true);
                    PmProjectApi.Set(sample, "LeftPressed", i == 0);
                    PmProjectApi.Set(sample, "LeftHeld", i < points.Length);
                    PmProjectApi.Set(sample, "LeftReleased", i == points.Length);
                    PmProjectApi.Set(sample, "Shift", erase);
                    frame.SetValue(tool, sample);
                    update.Invoke(tool, null);
                    if (handler == "UpdatePhotoPick" || handler == "UpdatePerimeter") break;
                }
            }
            finally { frame.SetValue(tool, old); }
        }
    }
}
