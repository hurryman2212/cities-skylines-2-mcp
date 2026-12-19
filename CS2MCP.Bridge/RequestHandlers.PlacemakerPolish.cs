using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Game.Buildings;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        internal sealed class PolishInput
        {
            public static readonly string[] Kinds = { "home", "shop", "office", "industry" };
            private static readonly string[] Flags = { "on", "frozen", "newHouses", "levelUps", "gameChanges", "gameRemovals" };
            private static readonly string[] Options = { "painted", "lawns", "planting", "features", "paths", "rocks", "groundPaint", "shopPaving" };
            public JObject Data;
            public string Action, Scope, Look, Zone, Kind;
            public bool DryRun, ConfirmMass;
            public float2[] Ring;
            public Dictionary<string, float> Changes;
            public bool Bulk => Action == "apply" || Action == "remove";
            public bool Mass(int count) => (Bulk && Scope is "city" or "kind" or "zone") || count > OutgrowCommand.Limit;

            // v2's "erase" mode stamps the zone default. Painting "off" is
            // the native brush operation that actually clears the lot flag.
            public static (string Mode, string Look) Brush(string mode, string look) =>
                mode == "erase" ? ("paint", "off") : (mode, look);

            public string Parse(string raw, IReadOnlyDictionary<string, OutgrowControl> knobs)
            {
                try { Data = MaterialInput.Parse(raw); }
                catch (JsonException) { return "expected a JSON object with unique fields"; }
                if (Data?["action"]?.Type != JTokenType.String || Data["dryRun"]?.Type != JTokenType.Boolean)
                    return "provide action and an explicit boolean dryRun";
                Action = (string)Data["action"];
                DryRun = (bool)Data["dryRun"];
                string allowed = Action switch
                {
                    "city" => "flags",
                    "options" => "options",
                    "apply" or "remove" => "scope kind zone points look changes confirmMass",
                    "zone" => "zone look",
                    "kind" => "kind look",
                    "select" => "look",
                    "knobs" => "look changes theme confirmMass",
                    "live" => "on confirmMass",
                    "save" or "reset" => "look confirmMass",
                    "revert" => "look",
                    "saveAs" or "copy" or "rename" => "look name",
                    "delete" => "look expectedVersion confirmMass",
                    "color" => "look color",
                    "setting" => "look setting value confirmMass",
                    "brush" => "brush pick width look",
                    "lens" => "on lensMode cityOpen",
                    "mode" => "mode",
                    _ => null,
                };
                if (allowed == null || !MaterialInput.Only(Data, ("action dryRun " + allowed).Split(' ')))
                    return "unsupported Outgrow action or unrelated input";
                foreach (var p in Data)
                {
                    if (p.Key is "on" or "cityOpen" or "confirmMass")
                    {
                        if (p.Value.Type != JTokenType.Boolean) return $"{p.Key} must be boolean";
                    }
                    else if (p.Key is "options" or "flags" or "changes")
                    {
                        if (!(p.Value is JObject obj) || obj.Count == 0) return $"provide a nonempty {p.Key} object";
                    }
                    else if (p.Key == "width")
                    {
                        if (!MaterialInput.Numeric(p.Value, 4, 300)) return "brush width must be 4..300 metres";
                    }
                    else if (p.Key == "expectedVersion")
                    {
                        if (p.Value.Type != JTokenType.Integer || !MaterialInput.Numeric(p.Value, 0, int.MaxValue))
                            return "invalid looks version";
                    }
                    else if (p.Key != "dryRun" && p.Key != "points" && (p.Value.Type != JTokenType.String ||
                        string.IsNullOrWhiteSpace((string)p.Value) || ((string)p.Value).Length > 256 ||
                        ((string)p.Value).Any(c => char.IsControl(c) || c == '|')))
                        return $"invalid {p.Key}";
                }
                ConfirmMass = (bool?)Data["confirmMass"] ?? false;
                Look = (string)Data["look"];
                Zone = (string)Data["zone"];
                Kind = (string)Data["kind"];
                Scope = (string)Data["scope"];
                if (Kind != null && !Kinds.Contains(Kind)) return "choose home, shop, office or industry";
                if (Action == "city" || Action == "options")
                {
                    bool city = Action == "city";
                    if (!(Data[city ? "flags" : "options"] is JObject values)
                        || !MaterialInput.Only(values, city ? Flags : Options)) return "unknown or missing Outgrow options";
                    foreach (var p in values)
                        if (p.Key == "painted" ? !MaterialInput.Numeric(p.Value, 0, 100, true) : p.Value.Type != JTokenType.Boolean)
                            return "painted must be an integer 0..100 and switches must be boolean";
                    return null;
                }
                if (Bulk)
                {
                    // InScope in v2 treats any unrecognized string as the whole city.
                    if (Scope is not ("city" or "kind" or "zone" or "area" or "selection")
                        || (Scope == "kind") != (Kind != null) || (Scope == "zone") != (Zone != null)
                        || (Scope == "area") != (Data["points"] != null))
                        return "choose an explicit scope and provide only its kind, zone or points";
                    if ((Scope != "area" || Action != "apply") && (Look != null || Data["changes"] != null))
                        return "only apply to an explicit area accepts look or changes";
                    if (Scope == "area")
                    {
                        if (Data["points"]?.Type != JTokenType.String) return "expected polygon as x,z pairs";
                        string error = SurfacePolygon.Parse((string)Data["points"], 0.01f, out var ring);
                        if (error != null) return error;
                        Ring = ring.Select(p => new float2(p.X, p.Z)).ToArray();
                        if (Action == "apply") Look ??= "zone";
                    }
                }
                else if (Action == "mode")
                    return (string)Data["mode"] is "outgrow" or "painter" or "off" ? null : "invalid mode";
                else if (Action == "live") return Data["on"] == null ? "provide on" : null;
                else if (Action == "lens")
                    return Data.Count > 2 && (string)Data["lensMode"] is null or "status" or "types" ? null : "invalid lens options";
                else if (Action == "brush")
                {
                    if (Data.Count <= 2 || (string)Data["brush"] is not (null or "off" or "paint" or "erase")
                        || (string)Data["pick"] is not (null or "brush" or "building" or "street")
                        || ((string)Data["brush"] == "paint") != (Look != null))
                        return "choose brush controls, specifying a look only when painting";
                }
                else if (Look == null || (Action == "zone" && Zone == null) || (Action == "kind" && Kind == null))
                    return "provide an exact look and the requested zone or kind";
                if (Action is "saveAs" or "copy" or "rename")
                {
                    string name = (string)Data["name"];
                    if (!MaterialInput.Name(name) || name.Length > 40) return "provide a safe name up to 40 characters";
                }
                if (Action == "delete" && Data["expectedVersion"] == null) return "provide expectedVersion from looksVersion";
                if (Action == "color")
                {
                    string color = (string)Data["color"];
                    if (color?.Length != 7 || color[0] != '#' || !color.Skip(1).All(Uri.IsHexDigit)) return "use #RRGGBB";
                }
                if (Action == "setting" && (Data["setting"] == null || Data["value"] == null)) return "provide setting and value";
                if (Action == "knobs" && Data["changes"] == null && Data["theme"] == null) return "provide changes or theme";
                if (Data["changes"] is JObject changes)
                {
                    Changes = new Dictionary<string, float>();
                    foreach (var p in changes)
                    {
                        if (!knobs.TryGetValue(p.Key, out var knob) || !MaterialInput.Numeric(p.Value, knob.min, knob.max)
                            || !knob.Accepts((double)p.Value)) return $"invalid Outgrow knob '{p.Key}'";
                        Changes.Add(p.Key, (float)p.Value);
                    }
                }
                return null;
            }
        }

        internal sealed class PolishSetting
        {
            public string id, kind, unit, value;
            public float min, max, step;
            public string[] options;

            public bool Accepts(string text)
            {
                bool Number(string input, out float n) =>
                    float.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n >= min && n <= max;
                if (kind == "slider") return Number(text, out _);
                if (kind != "mix") return (kind == "choice" || kind == "toggle") && options.Contains(text);
                string[] shares = text.Split(',');
                return shares.Length == options.Length && shares.All(s => Number(s, out _))
                    && shares.Any(s => Number(s, out float n) && n > 0);
            }

            public static PolishSetting[] For(Type looks, object look)
            {
                string type = (string)PmProjectApi.Call(looks, "KindOf", look);
                object values = PmProjectApi.Call(look, "Values");
                string theme = PmProjectApi.Text(look, "Theme");
                return ((IEnumerable)PmProjectApi.Call(looks, "PanelSettings", type)).Cast<object>().Select(s =>
                    new PolishSetting
                    {
                        id = PmProjectApi.Text(s, "Id"), kind = PmProjectApi.Text(s, "Kind"),
                        value = (string)PmProjectApi.Call(looks, "ValueOf", s, values, theme),
                        unit = PmProjectApi.Text(s, "Unit"), min = (float)PmProjectApi.Read(s, "Min"),
                        max = (float)PmProjectApi.Read(s, "Max"), step = (float)PmProjectApi.Read(s, "Step"),
                        options = PmProjectApi.Items(s, "Options").Select(o => PmProjectApi.Text(o, "Value")).ToArray(),
                    }).ToArray();
            }
        }

        private sealed class PolishSession
        {
            public readonly OutgrowApi Api;
            public readonly Dictionary<string, OutgrowControl> Knobs;
            private readonly object tool, settings;
            private readonly Type looks;
            private readonly string[] themes;
            private readonly Dictionary<string, object> byId;
            private readonly List<(string Id, string Kind, string Icon)> zones;
            private readonly Dictionary<string, (int Total, int Polished)> zoneStats;
            private readonly Dictionary<string, int> use;
            private readonly int[] totals, polished;
            private readonly object stats;

            public PolishSession(Assembly mod, OutgrowApi api, object painter)
            {
                Api = api;
                tool = painter;
                settings = PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Game.Tool.ToolRegistration"), "Settings");
                looks = PmProjectApi.TypeOf(mod, "Core.Neighbours.PolishLooks");
                Knobs = OutgrowControl.Discover(PmProjectApi.Items(looks, "Knobs"));
                themes = (string[])PmProjectApi.Read(looks, "Themes");
                byId = PmProjectApi.Items(api.Type, "Looks").ToDictionary(l => PmProjectApi.Text(l, "Id"));
                zones = (List<(string, string, string)>)PmProjectApi.Call(api.System, "Zones");
                stats = City("Stats");
                zoneStats = OutgrowApi.Field<Dictionary<string, (int, int)>>(stats, "Zones");
                use = OutgrowApi.Field<Dictionary<string, int>>(stats, "Looks");
                totals = OutgrowApi.Field<int[]>(stats, "KindTotal");
                polished = OutgrowApi.Field<int[]>(stats, "KindPolished");
            }

            private object City(string key) => PmProjectApi.Read(Api.Type, key);
            private object Read(string key) => PmProjectApi.Read(tool, key);
            private bool Is(string key) => (bool)Read(key);
            private string Current => (string)Read("PainterTheme");
            private (int Lots, int Yes) Selection => ((int, int))Read("PainterCount");
            private int Uses(string look) => look != null && use.TryGetValue(look, out int n) ? n : 0;
            private string ZoneKey(string zone) => (string)PmProjectApi.Call(Api.Type, "ZoneKey", zone);
            private object Flags() => new
            {
                on = !Api.Paused, frozen = Api.Frozen, newHouses = Api.AutoNewBuildings,
                levelUps = Api.AutoLevelUps, gameChanges = Api.AutoGameChanges, gameRemovals = Api.AutoGameRemovals,
            };

            public BridgeResponse Inspect(string id)
            {
                object selected = null;
                if (id != null && !byId.TryGetValue(id, out selected)) return BridgeResponse.Error(400, "unknown Outgrow look");
                var selection = Selection;
                object Option(string name) => PmProjectApi.Read(settings, name);
                return BridgeResponse.Json(new
                {
                    featureEnabled = Api.FeatureEnabled, switchesRead = Api.SwitchesRead, flags = Flags(),
                    options = new
                    {
                        painted = Option("PolishPaintedGardens"), lawns = Option("PolishLawns"),
                        planting = Option("PolishPlanting"), features = Option("PolishFeatures"),
                        paths = Option("PolishPaths"), rocks = Option("PolishRocks"),
                        groundPaint = Option("PolishGroundPaint"), shopPaving = Option("PolishPavedFill"),
                    },
                    busy = Api.Busy, waiting = Api.Waiting, total = City("StatusTotal"), polished = City("StatusPolished"),
                    restoring = City("StatusRestoring"), progress = City("OutgrowProgress"),
                    queue = new { planning = PmProjectApi.Read(stats, "Planning"), toFit = PmProjectApi.Read(stats, "ToFit"),
                        stamps = PmProjectApi.Read(stats, "Stamps"), pieces = PmProjectApi.Read(stats, "Pieces") },
                    kinds = PolishInput.Kinds.Select((kind, i) => new
                    {
                        kind, look = PmProjectApi.Call(Api.Type, "ZoneTheme", kind), total = totals[i], polished = polished[i],
                    }).ToArray(),
                    zones = zones.Select(z =>
                    {
                        zoneStats.TryGetValue(z.Id, out var n);
                        return new
                        {
                            zone = z.Id, kind = z.Kind, bulkKey = ZoneKey(z.Id), total = n.Total, polished = n.Polished,
                            look = Api.ZoneLook(z.Id, z.Kind), own = PmProjectApi.Call(Api.Type, "ZoneHasOwnLook", z.Id),
                            defaultLook = PmProjectApi.Call(Api.Type, "DefaultZoneLook", z.Id, z.Kind),
                        };
                    }).ToArray(),
                    looksVersion = City("LooksVersion"),
                    looks = byId.Select(pair => new
                    {
                        id = pair.Key, name = PmProjectApi.Text(pair.Value, "Name"), used = Uses(pair.Key),
                        custom = PmProjectApi.Read(pair.Value, "Custom"), edited = PmProjectApi.Read(pair.Value, "Edited"),
                        theme = PmProjectApi.Text(pair.Value, "Theme"), color = PmProjectApi.Call(looks, "ColorOf", pair.Value),
                        kind = PmProjectApi.Call(looks, "KindOf", pair.Value),
                    }).ToArray(),
                    detail = selected == null ? null : new
                    {
                        id, values = PmProjectApi.Call(selected, "Values"), knobs = Knobs.Values,
                        settings = PolishSetting.For(looks, selected), themes, swatches = PmProjectApi.Read(looks, "Swatches"),
                    },
                    editor = new
                    {
                        look = Current, changes = Read("PolishChanges"), live = Is("PolishLive"), painter = Is("Painter"),
                        outgrow = Is("OutgrowMode"), shapeVersion = Read("ShapeVersion"),
                        selected = selection.Lots, polished = selection.Yes,
                    },
                    brush = new
                    {
                        brush = !Is("OutgrowBrushOn") ? "off" : !Is("OutgrowBrushPainting") ? "zone"
                            : (string)Read("OutgrowBrushLook") == "off" ? "erase" : "paint",
                        look = Read("OutgrowBrushLook"), pick = Read("OutgrowPick"), width = Read("OutgrowBrushWidth"),
                    },
                    lens = new
                    {
                        on = Is("OutgrowLens"), cityOpen = Is("OutgrowCityOpen"), lensMode = Read("OutgrowLensMode"),
                        counts = City("LensCounts"), types = City("LensTypeCounts"),
                    },
                    note = "Counts are snapshots. Zone bulk actions group zones with the same bulkKey, including EU and NA variants.",
                });
            }

            public BridgeResponse Change(PolishInput cmd, Func<Entity, bool> eligible)
            {
                var a = cmd.Data;
                string action = cmd.Action, id = cmd.Look;
                object look = null;
                bool special = (action is "zone" or "kind" && id is "auto" or "off")
                    || (action is "select" or "apply" or "brush" && id == "zone");
                if (id != null && !special && !byId.TryGetValue(id, out look))
                    return BridgeResponse.Error(400, "choose a listed Outgrow look");
                if (cmd.Zone != null && !zones.Any(z => z.Id == cmd.Zone))
                    return BridgeResponse.Error(400, "expected an exact Outgrow zone ID");
                if (!Api.SwitchesRead || !Api.FeatureEnabled || Is("Building"))
                    return BridgeResponse.Error(409, "Outgrow is disabled or Placemaker is loading or building");
                if (cmd.Bulk) return Stamp(cmd, eligible);

                bool custom = look != null && (bool)PmProjectApi.Read(look, "Custom");
                if ((action is "rename" or "delete") && !custom)
                    return BridgeResponse.Error(400, "only custom looks can be renamed or deleted");
                if (action == "delete" && (int)a["expectedVersion"] != (int)City("LooksVersion"))
                    return BridgeResponse.Error(409, "looks changed, inspect them again before deleting");
                if (action == "reset" && !(bool)PmProjectApi.Read(look, "Edited"))
                    return BridgeResponse.Error(400, "reset requires an edited built-in look");
                if (action == "setting" && !PolishSetting.For(looks, look)
                    .Any(s => s.id == (string)a["setting"] && s.Accepts((string)a["value"])))
                    return BridgeResponse.Error(400, "invalid panel setting, option, slider or mix");
                int theme = Array.IndexOf(themes, (string)a["theme"]);
                if (a["theme"] != null && theme < 0) return BridgeResponse.Error(400, "invalid Outgrow theme");
                if (action is "save" or "saveAs" or "revert" or "color" or "knobs" && id != Current)
                    return BridgeResponse.Error(409, "select this look in the painter first");
                if (action is "copy" or "select" or "reset" or "setting" or "delete" && Read("PolishChanges") != null)
                    return BridgeResponse.Error(409, "save or revert the current unsaved look before switching");
                if (action == "live" && (bool)a["on"] && (!Is("Painter") || Api.Paused))
                    return BridgeResponse.Error(409, "live stamping requires an active, visible painter");
                if (action == "brush" && (string)a["brush"] is "paint" or "erase" && Api.Paused)
                    return BridgeResponse.Error(409, "show Outgrow before activating the brush");

                bool refresh = action is "save" or "reset" or "setting" or "delete";
                bool autoStamp = action == "live" ? (bool)a["on"]
                    : Is("PolishLive") && (Is("Painter") || (string)a["mode"] == "painter")
                    && action is "select" or "copy" or "saveAs" or "knobs" or "save" or "revert" or "reset" or "setting" or "delete" or "mode";
                int affected = refresh ? Uses(id) : 0;
                if (autoStamp)
                {
                    affected = Math.Max(affected, Selection.Lots);
                    if (affected > OutgrowCommand.Limit && a["confirmMass"] == null && action != "live")
                        return BridgeResponse.Error(409, "disable live stamping before editing a large selection");
                }
                bool mass = cmd.Mass(affected);
                if (mass && !cmd.DryRun && !cmd.ConfirmMass) return Confirm();
                int version = (int)City("LooksVersion");
                if (!cmd.DryRun)
                {
                    Edit(cmd, theme);
                    if (action is "copy" or "saveAs" or "delete" or "color" or "reset" or "setting" or "rename" or "save"
                        && version == (int)City("LooksVersion"))
                        return BridgeResponse.Error(409, "Placemaker declined the look change");
                }
                return BridgeResponse.Json(new
                {
                    action, dryRun = cmd.DryRun, accepted = !cmd.DryRun, valid = true, requiresConfirmation = mass,
                    requested = a, flags = Flags(), activeLook = Current, changes = Read("PolishChanges"),
                    looksVersion = City("LooksVersion"), estimatedAffected = affected,
                    note = refresh ? "Saved looks are shared across cities. Changes can replan existing lots and deletion resets references."
                        : autoStamp ? "Live mode stamps the painter selection when the editor changes."
                        : action == "options" ? "Outgrow options are shared mod settings."
                        : "Read Outgrow again to check the active controls.",
                });
            }

            private static BridgeResponse Confirm() =>
                BridgeResponse.Error(409, "preview the affected scope, then send confirmMass=true for this bulk change");

            private void Edit(PolishInput cmd, int theme)
            {
                JObject a = cmd.Data;
                string id = cmd.Look;
                void CityEdit(string key, string value) => PmProjectApi.Call(tool, "PolishCity", key, value);
                void LookEdit(string op, string value) => PmProjectApi.Call(tool, "PolishLookAction", op, value);
                string Bool(JToken token) => (bool)token ? "true" : "false";
                switch (cmd.Action)
                {
                    case "city":
                        foreach (var p in (JObject)a["flags"]) CityEdit(p.Key, Bool(p.Value));
                        break;
                    case "options":
                        foreach (var p in (JObject)a["options"])
                            PmProjectApi.Call(tool, "SetPolishOption", p.Key, p.Key == "painted" ? (double)p.Value : (bool)p.Value ? 1d : 0d);
                        break;
                    case "kind":
                        CityEdit(cmd.Kind == "industry" ? "industry" : cmd.Kind + "s", id);
                        break;
                    case "zone": PmProjectApi.Call(tool, "SetPolishZoneLook", cmd.Zone, id == "auto" ? "" : id); break;
                    case "mode":
                        string mode = (string)a["mode"];
                        PmProjectApi.Call(tool, "SetOutgrowMode", mode == "outgrow");
                        if (mode == "painter" || (mode == "off" && Is("Painter")))
                            PmProjectApi.Call(tool, "SelectRecipe", mode == "painter" ? "polishGardens" : "");
                        break;
                    case "brush":
                        if (a["pick"] != null) CityEdit("pick", (string)a["pick"]);
                        if (a["width"] != null) PmProjectApi.Call(tool, "SetOutgrowBrushWidth", (float)a["width"]);
                        if (a["brush"] != null)
                        {
                            var brush = PolishInput.Brush((string)a["brush"], id);
                            if (brush.Mode != "off")
                            {
                                PmProjectApi.Call(tool, "SetOutgrowMode", true);
                                CityEdit("cityOpen", "true");
                            }
                            PmProjectApi.Call(tool, "SetOutgrowBrush", brush.Mode, brush.Look);
                        }
                        break;
                    case "lens":
                        if (a["cityOpen"] != null) CityEdit("cityOpen", Bool(a["cityOpen"]));
                        if (a["lensMode"] != null) CityEdit("lensMode", (string)a["lensMode"]);
                        if (a["on"] != null) CityEdit("lens", Bool(a["on"]));
                        break;
                    case "select": PmProjectApi.Call(tool, "SetPainterTheme", id); break;
                    case "live": PmProjectApi.Call(tool, "SetPolishLive", (bool)a["on"]); break;
                    case "knobs":
                        if (theme >= 0) PmProjectApi.Call(tool, "SetPolishKnob", "theme", (double)theme);
                        if (cmd.Changes != null)
                            foreach (var p in cmd.Changes) PmProjectApi.Call(tool, "SetPolishKnob", p.Key, (double)p.Value);
                        break;
                    case "save": case "revert": LookEdit(cmd.Action, ""); break;
                    case "saveAs": LookEdit("saveAs", (string)a["name"]); break;
                    case "copy": LookEdit("saveTypeAs", id + "|" + (string)a["name"]); break;
                    case "rename": LookEdit("renameType", id + "|" + (string)a["name"]); break;
                    case "reset": LookEdit("resetType", id); break;
                    case "delete": LookEdit("deleteType", id); break;
                    case "color": LookEdit("color", (string)a["color"]); break;
                    case "setting": LookEdit("setting", id + "|" + (string)a["setting"] + "|" + (string)a["value"]); break;
                    default: throw new InvalidOperationException("unsupported painter operation");
                }
            }

            private BridgeResponse Stamp(PolishInput cmd, Func<Entity, bool> eligible)
            {
                if (Api.Paused) return BridgeResponse.Error(409, "show Outgrow before stamping");
                bool apply = cmd.Action == "apply";
                int matched, affected;
                string filter = null;
                string[] aliases = null;
                List<Entity> targets = null;
                switch (cmd.Scope)
                {
                    case "selection":
                        if (!Is("Painter")) return BridgeResponse.Error(409, "select an area in painter mode first");
                        var selected = Selection;
                        matched = selected.Lots;
                        affected = apply ? matched : selected.Yes;
                        break;
                    case "area":
                        var lots = Api.LotsInside(cmd.Ring);
                        matched = lots.Count;
                        if (matched > 4096) return BridgeResponse.Error(400, "select an area with at most 4096 lots");
                        targets = new List<Entity>();
                        foreach (Entity lot in lots)
                        {
                            if (!eligible(lot)) continue;
                            if (!apply && !(bool)PmProjectApi.Call(Api.System, "IsYes", lot)) continue;
                            if (apply && cmd.Look == "zone")
                            {
                                string zone = Api.Zone(lot);
                                var z = zones.FirstOrDefault(row => row.Id == zone);
                                if (z.Id == null || !byId.ContainsKey(Api.ZoneLook(zone, z.Kind))) continue;
                            }
                            targets.Add(lot);
                        }
                        affected = targets.Count;
                        break;
                    case "kind":
                        int i = Array.IndexOf(PolishInput.Kinds, cmd.Kind);
                        filter = "kind:" + cmd.Kind;
                        matched = totals[i];
                        affected = apply ? matched : polished[i];
                        break;
                    case "zone":
                        filter = "zone:" + cmd.Zone;
                        string key = ZoneKey(cmd.Zone);
                        aliases = zones.Where(z => ZoneKey(z.Id) == key).Select(z => z.Id).ToArray();
                        var counts = zoneStats.Where(z => ZoneKey(z.Key) == key).Select(z => z.Value).ToArray();
                        matched = counts.Sum(n => n.Total);
                        affected = apply ? matched : counts.Sum(n => n.Polished);
                        break;
                    case "city":
                        matched = (int)City("StatusTotal");
                        affected = apply ? matched : (int)City("StatusPolished");
                        break;
                    default: return BridgeResponse.Error(400, "invalid bulk scope");
                }
                bool mass = cmd.Mass(matched);
                if (!cmd.DryRun)
                {
                    if (mass && !cmd.ConfirmMass) return Confirm();
                    if (cmd.Scope == "selection" || cmd.Scope == "area")
                    {
                        if (affected <= 0) return BridgeResponse.Error(409, "no eligible lots to stamp");
                        if (targets != null)
                            Api.Stamp(targets, new OutgrowCommand { Action = cmd.Action, Look = cmd.Look, Changes = cmd.Changes });
                        else PmProjectApi.Call(tool, "PolishStamp", apply);
                    }
                    else if (apply) PmProjectApi.Call(Api.Type, "PolishEverything", (byte)0, filter);
                    else PmProjectApi.Call(Api.Type, "RemoveAll", (object)filter);
                }
                return BridgeResponse.Json(new
                {
                    action = cmd.Action, scope = cmd.Scope, filter, aliases, dryRun = cmd.DryRun, queued = !cmd.DryRun,
                    requiresConfirmation = mass, matched, estimatedAffected = affected,
                    look = cmd.Scope == "selection" ? Current : cmd.Look,
                    sample = targets?.Take(20).Select(e => $"{e.Index}:{e.Version}").ToArray(),
                    note = targets == null
                        ? "Native stamping uses current zone defaults or the painter selection. Off zones may remove existing looks. Counts are snapshots."
                        : "Includes lots touching the outline. Skips unavailable, unfinished, condemned and inactive zone targets. Check lot IDs after processing.",
                });
            }
        }

        private BridgeResponse PlacemakerPolish(BridgeRequest request, Assembly mod)
        {
            bool write = request.Path == "/build/placemaker/polish";
            if ((!write && request.Path != "/placemaker/polish") || request.Method != (write ? "POST" : "GET"))
                return BridgeResponse.Error(405, "GET /placemaker/polish or POST /build/placemaker/polish");
            if (write ? request.Query.Count != 0 : request.Query.Keys.Any(k => k != "look") || !string.IsNullOrEmpty(request.Body))
                return BridgeResponse.Error(400, "use a GET with optional look or a JSON POST");
            Type type = PmProjectApi.TypeOf(mod, "Game.Neighbours.NeighbourPolishSystem");
            var system = World.GetExistingSystemManaged(type);
            object tool = PlacemakerTool(mod);
            if (system == null || !system.Enabled || tool == null) return BridgeResponse.Error(503, "Outgrow is unavailable");
            var session = new PolishSession(mod, new OutgrowApi(type, system), tool);
            if (!write) return session.Inspect(request.Query.TryGetValue("look", out string look) ? look : null);
            var input = new PolishInput();
            string error = input.Parse(request.Body, session.Knobs);
            if (error != null) return BridgeResponse.Error(400, error);
            if (GridToolsBusy() || (bool)PmProjectApi.Read(PmProjectApi.Build(mod), "Busy"))
                return BridgeResponse.Error(409, "a construction operation is in progress");
            if (input.Action == "brush" && (string)input.Data["brush"] is "paint" or "erase"
                && !(bool)PmProjectApi.Read(tool, "IsActive")
                && World.GetExistingSystemManaged<Game.Tools.ToolSystem>().activeTool?.GetType().Name != "DefaultToolSystem")
                return BridgeResponse.Error(409, "finish the active game tool before activating the brush");
            return session.Change(input, e => IsOutgrowLot(e) && !EntityManager.HasComponent<Condemned>(e)
                && !EntityManager.HasComponent<Game.Objects.UnderConstruction>(e));
        }
    }
}
