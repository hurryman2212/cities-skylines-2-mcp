using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        internal sealed class StudioPanelInput
        {
            public string Panel, Action, Id, Key;
            public JToken Value;
            public bool DryRun, Confirm, Arm;
            public int? ExpectedVersion;

            public void Parse(string body)
            {
                var data = MaterialInput.Parse(body);
                if (data == null || data["panel"]?.Type != JTokenType.String || data["action"]?.Type != JTokenType.String
                    || data["dryRun"]?.Type != JTokenType.Boolean) throw new ArgumentException("provide panel, action and boolean dryRun");
                Panel = (string)data["panel"];
                Action = (string)data["action"];
                DryRun = (bool)data["dryRun"];
                bool decals = Panel == "decals";
                if (!decals && Panel != "studio") throw new ArgumentException("choose studio or decals");
                string allowed = Action switch
                {
                    "pick" => "id arm",
                    "tool" or "view" or "arm" or "previewView" => "value",
                    "brush" => "key value",
                    "set" or "reset" or "seed" => "id key value expectedVersion",
                    "previewBg" when !decals => "value",
                    "new" when decals => "id value",
                    "saveNew" or "rename" when decals => "id value",
                    "duplicate" when decals => "id",
                    "discard" when decals => "id confirm",
                    "shape" or "cut" when decals => "id key value",
                    "drawn" when decals => "value confirm",
                    _ => throw new ArgumentException("unsupported action for this panel"),
                };
                if (!MaterialInput.Only(data, ("panel action dryRun " + allowed).Split(' ')))
                    throw new ArgumentException("unexpected panel arguments");
                foreach (string k in new[] { "id", "key" })
                    if (data[k] != null && (data[k].Type != JTokenType.String || string.IsNullOrWhiteSpace((string)data[k])
                        || ((string)data[k]).Length > 160 || ((string)data[k]).Any(char.IsControl)))
                        throw new ArgumentException("invalid " + k);
                Id = (string)data["id"];
                Key = (string)data["key"];
                Value = data["value"];
                if ((data["arm"] != null && data["arm"].Type != JTokenType.Boolean)
                    || (data["confirm"] != null && data["confirm"].Type != JTokenType.Boolean))
                    throw new ArgumentException("arm and confirm must be boolean");
                Arm = (bool?)data["arm"] ?? false;
                Confirm = (bool?)data["confirm"] ?? false;
                if (allowed.Contains("id") && Id == null) throw new ArgumentException("provide the exact panel item ID");
                if ((allowed.Contains("key") && Action != "seed") != (Key != null))
                    throw new ArgumentException("check the setting key");
                bool noValue = Action is "seed" or "reset" or "duplicate" or "discard" or "pick"
                    || (Action is "shape" or "cut" && Key is "clear" or "undo");
                if (Action != "new" && noValue != (Value == null)) throw new ArgumentException("check the action value");
                if (Value != null && !(Value.Type is JTokenType.Boolean or JTokenType.Float or JTokenType.Integer
                    || (Value.Type == JTokenType.String && ((string)Value).Length <= 256 && !((string)Value).Any(char.IsControl))
                    || (Action is "shape" or "cut" && Value is JArray pair && pair.Count == 2)))
                    throw new ArgumentException("provide a scalar or a normalized coordinate pair");
                bool revision = !decals && Action is "set" or "reset" or "seed";
                if (revision != (data["expectedVersion"] != null)
                    || (revision && (data["expectedVersion"].Type != JTokenType.Integer
                    || !MaterialInput.Numeric(data["expectedVersion"], 0, int.MaxValue))))
                    throw new ArgumentException("expectedVersion is required only for Studio paint edits");
                ExpectedVersion = (int?)data["expectedVersion"];
                if (!DryRun && (Action == "discard" || (Action == "drawn" && Text == "clear")) && !Confirm)
                    throw new ArgumentException("set confirm=true to discard edits or clear the current drawing");
            }

            public string Text => Value == null ? "" : Value.Type == JTokenType.String ? (string)Value
                : Value is JArray a ? string.Join(",", a.Select(v => v.ToString(Formatting.None))) : Value.ToString(Formatting.None);

            public bool Choice(params string[] values) => Value?.Type == JTokenType.String && values.Contains(Text);

            public bool Brush(JObject current)
            {
                if (current?[Key] == null) return false;
                bool Number(double lo, double hi) => MaterialInput.Numeric(Value, lo, hi);
                bool flag = Value?.Type == JTokenType.Boolean;
                if (Key == "size") return Number((double)current["sizeMin"], (double)current["sizeMax"]);
                if (Panel == "studio") return Key switch
                {
                    "strength" => Number(.01, 1),
                    "softness" or "sizeVariety" => Number(0, 1),
                    "angle" or "turn" => Number(0, 360),
                    "shape" => Choice("round"),
                    "density" => Number(.1, 100),
                    "turnRandom" or "onRoads" or "onWalks" => flag,
                    "stampSize" => Number(.25, 4),
                    "edge" => Choice("crisp", "soft", "ragged"),
                    "layer" => Choice("below", "normal", "above"),
                    "surfaceMode" => Choice("points", "rect"),
                    "areaMode" => Choice("points", "rect", "paint"),
                    "lineWidth" => Number(.1, 30),
                    _ => false,
                };
                return Key switch
                {
                    "step" => current["steps"] is JArray steps && MaterialInput.Numeric(Value, 0, steps.Count - 1, true),
                    "mirror" or "mirrorRandom" or "turnRandom" or "joined" or "followRoads" => flag,
                    "amount" or "clumping" or "sizeVariety" => Number(0, 1),
                    "ground" => Choice("any", "grass", "paved"),
                    "edges" => Choice("even", "thin", "gather"),
                    "drawBy" => Choice("points", "rect", "paint"),
                    "lineWidth" => Number(.1, 20),
                    "spacing" => Number(.2, 20),
                    "paintsOn" => Choice("groundRoads", "ground", "roads", "everything"),
                    "reach" => Choice("normal", "thin", "tall", "taller"),
                    "lift" => Number(-1, 2) && current["lifts"].Any(x => (double)x == (double)Value),
                    _ => false,
                };
            }

            public bool Drawing(int count)
            {
                var pair = Value as JArray;
                return Key switch
                {
                    "point" => count < (Action == "cut" ? 32 : 256) && pair?.Count == 2
                        && pair.All(n => MaterialInput.Numeric(n, 0, 1)),
                    "undo" or "clear" => count > 0,
                    "smooth" when Action == "shape" => MaterialInput.Numeric(Value, 0, 1),
                    "mirror" when Action == "shape" => Value.Type == JTokenType.Boolean,
                    "mode" when Action == "shape" => Choice("points", "paint"),
                    "remove" when Action == "cut" => Value.Type == JTokenType.Integer && MaterialInput.Numeric(Value, 0, count - 1),
                    "tol" or "soft" when Action == "cut" => pair?.Count == 2 && pair[0].Type == JTokenType.Integer
                        && MaterialInput.Numeric(pair[0], 0, count - 1) && MaterialInput.Numeric(pair[1], 0, 100),
                    _ => false,
                };
            }

            public bool Setting(JObject spec, Func<string, bool> available)
            {
                if (spec == null || spec["action"] != null || (string)spec["id"] != Key) return false;
                if (Action == "reset") return (string)spec["widget"] != "image";
                if (Value is JArray) return false;
                if ((string)spec["widget"] == "text")
                    return Value.Type == JTokenType.String && Text.Length <= ((int?)spec["maxLength"] ?? 24)
                        && Text.IndexOfAny(new[] { '<', '>' }) < 0;
                return MaterialInput.Control(spec, Value, available);
            }
        }

        private sealed class StudioPanelState
        {
            private readonly Assembly mod;
            private readonly object tool, maker;
            private readonly JObject doc;
            private const BindingFlags Local = BindingFlags.NonPublic | BindingFlags.Instance;

            public StudioPanelState(Assembly mod, object tool)
            {
                this.mod = mod;
                this.tool = tool;
                maker = PmProjectApi.Read(mod.GetType(Maker + "DecalsPanel", true), "Instance");
                doc = (JObject)PmProjectApi.Read(mod.GetType(Maker + "MakerTypesHost", true), "Doc")
                    ?? throw new InvalidOperationException("Decal Maker definitions are unavailable");
            }

            // The public Json() builds asynchronously and can return a stale snapshot.
            // Read only the fixed v2 panel fields, especially before changing a draft.
            private object Member(string name) => maker.GetType().GetField(name, Local).GetValue(maker);
            private object Work => Member("_work");
            private IEnumerable<object> Saved => ((IEnumerable)Member("_saved")).Cast<object>();
            private object Studio(string key) => PmProjectApi.Read(tool, key);
            private JObject PaintBrush => JObject.Parse(PmProjectApi.Call(Studio("StudioBrush"), "ToJson").ToString());
            private bool Unsaved => Work != null && (bool)maker.GetType().GetMethod("Unsaved", Local).Invoke(maker, new[] { Work });
            private IEnumerable<JObject> Types => doc["groups"].Children<JObject>().SelectMany(g => g["types"].Children<JObject>());
            private JObject TypeSpec(string id) => Types.FirstOrDefault(t => (string)t["id"] == id);
            private IEnumerable<JObject> Controls(JObject type)
            {
                var fields = (IEnumerable)maker.GetType().GetMethod("SettingsOf", Local).Invoke(maker, new object[] { type });
                return fields.Cast<object>().Select(item => (JObject)PmProjectApi.Read(item, "S"));
            }
            private static string Picture(JObject type) => (string)type["settings"]?.Children<JObject>()
                .FirstOrDefault(f => (string)f["widget"] == "image" && f["gatedBy"] == null)?["id"];

            public object State(bool details, string type = null)
            {
                object work = Work;
                var spec = TypeSpec(type ?? (work == null ? "" : PmProjectApi.Text(work, "Type")));
                if (type != null && spec == null) throw new ArgumentException("unknown Decal Maker type");
                return new
                {
                    studio = new
                    {
                        open = Studio("StudioOpen"), mode = Studio("StudioMode"), tool = Studio("StudioToolId"),
                        armed = Studio("StudioArmed"), selected = Studio("StudioSelected"), view = Studio("StudioViewId"),
                        brush = PaintBrush, version = Studio("StudioVersion"),
                    },
                    decals = new
                    {
                        open = Member("_open"), loaded = Member("_loaded"), tool = Member("_tool"),
                        armed = Member("_armed"), pending = Member("_armPending"), view = Member("_view"),
                        brush = Member("_brush"), version = Member("_version"),
                        draft = work == null ? null : new
                        {
                            id = PmProjectApi.Text(work, "Id"), type = PmProjectApi.Text(work, "Type"),
                            unsaved = Unsaved, seed = PmProjectApi.Read(work, "Seed"),
                            values = PmProjectApi.Read(work, "Values"), shape = PmProjectApi.Read(work, "Shape"),
                        },
                        saved = details ? Saved.Select(s => new
                        {
                            id = PmProjectApi.Text(s, "Id"), name = PmProjectApi.Text(s, "Name"),
                            type = PmProjectApi.Text(s, "Type"), mine = PmProjectApi.Read(s, "Mine"),
                        }).ToArray() : null,
                        types = details ? Types.Select(t => new { id = (string)t["id"], image = Picture(t) }).ToArray() : null,
                        controls = details && spec != null ? Controls(spec).ToArray() : null,
                    },
                };
            }

            public (string Verb, string A, string B) Plan(StudioPanelInput input)
            {
                bool decals = input.Panel == "decals";
                if (decals ? !(bool)Member("_open") || !(bool)Member("_loaded")
                    : !(bool)Studio("StudioMode") || !(bool)Studio("StudioOpen"))
                    throw new InvalidOperationException("open the requested panel in Placemaker first");
                string verb = input.Action, text = input.Text, id = input.Id, key = input.Key;
                bool ValidImage(string file) => PmImageAvailable(mod, file);
                bool ValidName() => input.Value.Type == JTokenType.String && MaterialInput.Name(text);
                switch (verb)
                {
                    case "arm":
                        if (input.Value.Type != JTokenType.Boolean) break;
                        if (decals && (bool)input.Value && Work == null && (string)Member("_tool") != "eraser")
                            throw new InvalidOperationException("pick or create a decal before arming");
                        if (!decals && (bool)input.Value && (string)Studio("StudioToolId") == "none")
                            throw new InvalidOperationException("choose a Studio tool before arming");
                        return (verb, text, "");
                    case "tool":
                        if (decals ? input.Choice("stamp", "scatter", "area", "line", "eraser")
                            : input.Choice("none", "brush", "points", "fill")) return (verb, text, "");
                        break;
                    case "brush":
                        if (input.Brush(decals ? (JObject)Member("_brush") : PaintBrush)) return (verb, key, text);
                        break;
                    case "view":
                        if (decals ? input.Choice("main") : input.Choice("main", "images", "newPaint")) return (verb, text, "");
                        if (decals && Work != null && input.Choice("cut", "shape"))
                        {
                            var type = TypeSpec(PmProjectApi.Text(Work, "Type"));
                            if (text == "cut" ? (string)type?["id"] == "picture" : (bool?)type?["outlined"] == true)
                                return (verb, text, "");
                        }
                        break;
                    case "previewBg":
                        if (input.Choice("ground", "checker")) return (verb, text, "");
                        break;
                    case "previewView":
                        if (input.Value.Type == JTokenType.Integer && (decals ? text is "1" or "4" : text is "4" or "16" or "32"))
                            return (verb, text, "");
                        break;
                    case "drawn":
                        if (input.Choice("back", "clear")) return (verb, text, "");
                        break;
                    default:
                        if (!decals) return PaintPlan(input);
                        if (verb is "new" or "duplicate" or "pick" && Unsaved)
                            throw new InvalidOperationException("save or explicitly discard the current draft before replacing it");
                        if (verb == "new")
                        {
                            var type = TypeSpec(id);
                            if (type == null) break;
                            if (Picture(type) != null ? input.Value?.Type != JTokenType.String || !ValidImage(text) : input.Value != null)
                                throw new ArgumentException("supply an available Studio image ID only for picture types");
                            return (verb, id, text);
                        }
                        if (verb is "pick" or "duplicate" or "rename")
                        {
                            object asset = Saved.FirstOrDefault(s => PmProjectApi.Text(s, "Id") == id);
                            if (asset == null) throw new ArgumentException("choose an exact saved decal ID");
                            if (verb == "pick") return ("pick", id, input.Arm ? "" : "select");
                            if (verb == "duplicate") return ("dup", id, "");
                            if ((bool)PmProjectApi.Read(asset, "Mine") && ValidName()) return ("rename", id, text);
                            break;
                        }
                        if (Work == null || PmProjectApi.Text(Work, "Id") != id)
                            throw new InvalidOperationException("the current Decal Maker draft ID must match");
                        if (verb == "saveNew" && ValidName()) return (verb, "", text);
                        if (verb == "discard" && Unsaved) return (verb, "", "");
                        if (verb == "seed") return (verb, "", "");
                        var spec = TypeSpec(PmProjectApi.Text(Work, "Type"));
                        if (spec == null) break;
                        if (verb is "shape" or "cut")
                        {
                            bool cut = verb == "cut";
                            if (cut ? (string)spec["id"] != "picture" : (bool?)spec["outlined"] != true) break;
                            string picks = (string)((JObject)PmProjectApi.Read(Work, "Values"))["cutPicks"] ?? "";
                            int n = cut ? picks.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Length
                                : ((JArray)((JObject)PmProjectApi.Read(Work, "Shape"))["points"]).Count;
                            if (input.Drawing(n)) return (verb, key, text);
                            break;
                        }
                        if (verb is "set" or "reset" && input.Setting(Controls(spec)
                            .LastOrDefault(c => (string)c["id"] == key), ValidImage))
                            return (verb, key, text);
                        break;
                }
                throw new ArgumentException("invalid tool, field or value for this panel and selection");
            }

            private (string, string, string) PaintPlan(StudioPanelInput input)
            {
                string id = input.Id;
                if (input.Action == "pick" && id == "ground") return ("pick", "", input.Arm ? "" : "select");
                var library = new MaterialLibrary(mod);
                var asset = PmProjectApi.Call(library.Library, "Paint", id);
                if (asset == null) throw new ArgumentException("choose a Studio paint or blend ID");
                string kind = PmProjectApi.Text(asset, "Kind");
                if (input.Action == "pick") return ("pick", id, input.Arm ? "" : "select");
                if (id != (string)Studio("StudioSelected") || (int)PmProjectApi.Read(asset, "Version") != input.ExpectedVersion
                    || kind == "blend" || !CustomMaterial(library, asset, id))
                    throw new InvalidOperationException("select a custom paint and supply its current material version");
                if (input.Action == "seed") return ("seed", "", "");
                var spec = library.Spec(kind);
                if (spec != null && input.Setting(library.Controls(spec).OfType<JObject>()
                    .FirstOrDefault(c => (string)c["id"] == input.Key), file => PmImageAvailable(mod, file)))
                    return (input.Action, input.Key, input.Text);
                throw new ArgumentException("invalid Studio paint control or value");
            }

            public void Dispatch(Unity.Entities.World world, StudioPanelInput input, (string Verb, string A, string B) operation)
            {
                var (verb, a, b) = operation;
                if (input.Panel == "decals")
                {
                    PmProjectApi.Call(maker, "Handle", world, verb, a, b);
                    return;
                }
                if (verb == "pick")
                {
                    if ((bool)Studio("StudioArmed")) PmProjectApi.Call(tool, "Studio", "arm", "false", "");
                    // An empty material paints the underlying ground. The native
                    // pick toggles, so set the requested arm state explicitly.
                    PmProjectApi.Call(tool, "Studio", verb, a, b);
                    if (input.Arm && !(bool)Studio("StudioArmed") && (string)Studio("StudioToolId") != "none")
                        PmProjectApi.Call(tool, "Studio", "arm", "true", "");
                    return;
                }
                PmProjectApi.Call(tool, "Studio", verb, a, b);
            }
        }

        private BridgeResponse PlacemakerStudioPanel(BridgeRequest request, Assembly mod)
        {
            bool write = request.Path == "/build/placemaker/studio-panel";
            if ((!write && request.Path != "/placemaker/studio-panel") || request.Method != (write ? "POST" : "GET"))
                return BridgeResponse.Error(405, "GET /placemaker/studio-panel or POST /build/placemaker/studio-panel");
            if (write ? request.Query.Count != 0 : request.Query.Keys.Any(k => k != "type") || !string.IsNullOrEmpty(request.Body))
                return BridgeResponse.Error(400, "use GET with optional type or a JSON POST");
            try
            {
                var tool = PlacemakerTool(mod);
                var panel = new StudioPanelState(mod, tool);
                if (!write) return BridgeResponse.Json(panel.State(true, request.Query.TryGetValue("type", out string type) ? type : null));
                var input = new StudioPanelInput();
                input.Parse(request.Body);
                if (GridToolsBusy() || (bool)PmProjectApi.Read(tool, "Building") || (bool)PmProjectApi.Read(PmProjectApi.Build(mod), "Busy"))
                    return BridgeResponse.Error(409, "a construction operation is in progress");
                var op = panel.Plan(input);
                if (!input.DryRun) panel.Dispatch(World, input, op);
                return BridgeResponse.Json(new
                {
                    panel = input.Panel, action = input.Action, dryRun = input.DryRun, dispatched = !input.DryRun,
                    state = panel.State(false),
                    note = "Arming and preview generation may continue over several frames. Recheck panel state before placing.",
                });
            }
            catch (Exception e) when (e is ArgumentException || e is JsonException || e is OverflowException)
            {
                return BridgeResponse.Error(400, e.Message);
            }
            catch (InvalidOperationException e) { return BridgeResponse.Error(409, e.Message); }
        }
    }
}
