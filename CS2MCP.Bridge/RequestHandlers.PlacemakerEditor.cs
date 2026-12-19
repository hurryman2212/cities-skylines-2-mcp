using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // One explicit operation per request. Unknown keys and mismatched types
        // are rejected before touching the live editor or its history.
        internal sealed class EditorInput
        {
            public string Action;
            public JObject Args;
            public bool DryRun, Confirm;
            public string Revision;
            private readonly HashSet<string> m_Read = new HashSet<string>();

            public void Parse(string body)
            {
                JObject input = MaterialInput.Parse(body);
                if (input == null || !MaterialInput.Only(input, "action", "args", "dryRun", "confirm", "revision")
                    || input["action"]?.Type != JTokenType.String
                    || (input["args"] != null && !(input["args"] is JObject))
                    || (input["dryRun"] != null && input["dryRun"].Type != JTokenType.Boolean)
                    || (input["confirm"] != null && input["confirm"].Type != JTokenType.Boolean)
                    || (input["revision"] != null && input["revision"].Type != JTokenType.String))
                    throw new ArgumentException("expected action, optional args object, revision and boolean dryRun/confirm");
                Action = (string)input["action"];
                DryRun = (bool?)input["dryRun"] ?? true;
                Confirm = (bool?)input["confirm"] ?? false;
                Revision = (string)input["revision"];
                Args = (JObject)input["args"] ?? new JObject();
            }

            public JToken Take(string key)
            {
                m_Read.Add(key);
                return Args[key] ?? throw new ArgumentException("missing " + key);
            }

            public void CheckKeys()
            {
                var extra = Args.Properties().FirstOrDefault(p => !m_Read.Contains(p.Name));
                if (extra != null) throw new ArgumentException("unexpected parameter " + extra.Name);
            }

            public string Text(string key, string fallback = null, int max = 128)
            {
                if (Args[key] == null && fallback != null) return fallback;
                var t = Take(key);
                if (t.Type != JTokenType.String || ((string)t).Length > max || ((string)t).Any(char.IsControl)
                    || (fallback == null && string.IsNullOrWhiteSpace((string)t)))
                    throw new ArgumentException("invalid " + key);
                return (string)t;
            }

            public string Choice(string key, params string[] values)
            {
                string s = Text(key);
                if (!values.Contains(s)) throw new ArgumentException("choose " + key + " from " + string.Join(", ", values));
                return s;
            }

            public bool Flag(string key, bool? fallback = null)
            {
                if (Args[key] == null && fallback.HasValue) return fallback.Value;
                var t = Take(key);
                if (t.Type != JTokenType.Boolean) throw new ArgumentException(key + " must be boolean");
                return (bool)t;
            }

            public float Number(string key, float min, float max)
            {
                var t = Take(key);
                if (!MaterialInput.Numeric(t, min, max)) throw new ArgumentException($"expected {key} in [{min},{max}]");
                return (float)t;
            }

            public int Integer(string key, int min, int max)
            {
                var t = Take(key);
                if (!MaterialInput.Numeric(t, min, max, true)) throw new ArgumentException($"expected integer {key} in [{min},{max}]");
                return (int)t;
            }

            public string Step()
            {
                string path = Text("path", "0");
                if (!PmValidStep(path)) throw new ArgumentException("invalid step path");
                return path;
            }

            public float2 Position() => new float2(Number("x", -7168, 7168), Number("z", -7168, 7168));

            public void RequireConfirmation()
            {
                if (!DryRun && !Confirm) throw new ArgumentException("preview first and set confirm=true to commit this operation");
            }
        }

        private static string PmEditorRevision(object tool) =>
            string.Join("/", new[] { "DesignVersion", "ShapeVersion", "EditingGroup", "PlanRevision" }
                .Select(k => PmProjectApi.Text(tool, k)));

        private static object EditorState(object tool, Assembly mod)
        {
            object shape = PmProjectApi.Read(tool, "Shape");
            var ring = shape == null ? null : (float3[])PmProjectApi.Read(shape, "Ring");
            var models = PmProjectApi.TypeOf(mod, "Core.Tool.UiModels");
            var rules = PmProjectApi.Read(tool, "BrushRules");
            var snap = PmProjectApi.TypeOf(mod, "Core.Tool.SnapOptions");
            int bits = (int)PmProjectApi.Read(tool, "SnapBits");
            var enabled = new Dictionary<string, bool>();
            foreach (var option in PmProjectApi.Items(snap, "All"))
                enabled[PmProjectApi.Text(option, "Item1")] = (bits & (int)PmProjectApi.Read(option, "Item2")) != 0;
            bool Flag(string key) => (bool)PmProjectApi.Read(tool, key);
            string Text(string key) => PmProjectApi.Text(tool, key);
            object primary = PmProjectApi.Call(tool, "SuitePrimaryInfo");
            return new
            {
                active = Flag("IsActive"), revision = PmEditorRevision(tool), stage = Text("Stage"),
                recipe = Text("RecipeId"), focus = Text("Focus"), editingGroup = PmProjectApi.Read(tool, "EditingGroup"),
                managedGroup = PmProjectApi.Read(tool, "ManagedGroup"), modified = Flag("Modified"),
                mode = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.SelectionModes"), "Id", PmProjectApi.Read(tool, "Mode")),
                areaClosed = Flag("AreaClosed"), areaM2 = PmProjectApi.Read(tool, "AreaM2"),
                pointCount = ring?.Length ?? 0, points = ring?.Take(128).Select(p => new { x = p.x, z = p.z }).ToArray(),
                brush = new { square = Flag("BrushSquare"), size = PmProjectApi.Read(tool, "BrushSize"),
                    angle = PmProjectApi.Read(tool, "BrushAngle"),
                    rules = JObject.Parse(PmProjectApi.Call(models, "BrushRulesJson", rules).ToString()) },
                snapping = Flag("SnappingOn"), snapOptions = enabled, selectOver = Flag("SelectOverOn"),
                selectOverAvailable = Flag("SelectOverAvailable"), keepArea = Flag("KeepArea"), ungrouped = Flag("BuildUngrouped"),
                views = new { underground = Flag("UndergroundView"), markers = Flag("MarkersView"), zoneGrid = Flag("ZoneGridView") },
                collapsed = Flag("PanelCollapsed"), preview = Text("PreviewModeSelected"), effectivePreview = Text("PreviewModeEffective"),
                studio = Flag("StudioMode"), outgrow = Flag("OutgrowMode"), anarchyAvailable = Flag("AnarchyAvailable"),
                block = Text("PickedBlockId"), photo = new { on = Flag("PhotoOn"), picking = Flag("PhotoPicking"),
                    done = PmProjectApi.Read(tool, "PhotoDone"), error = Text("PhotoErrorKey"),
                    file = System.IO.Path.GetFileName(Text("PhotoFile")) },
                anarchy = Flag("AnarchyEnabled"), canUndo = Flag("CanUndo"), canRedo = Flag("CanRedo"),
                planning = Flag("Planning"), stale = Flag("PlanStale"), building = Flag("Building"),
                permanentAcknowledged = Flag("PermanentAcknowledged"), markerKind = Text("MarkerKind"), touchKind = Text("TouchKind"),
                legend = PmProjectApi.Read(tool, "LegendVisibility"), previewingValue = Flag("ValuePreviewActive"),
                primary = new { kind = PmProjectApi.Read(primary, "Item1"), enabled = PmProjectApi.Read(primary, "Item2"),
                    reason = PmProjectApi.Read(primary, "Item3") },
            };
        }

        private BridgeResponse PlacemakerEditor(BridgeRequest request, Assembly mod)
        {
            object tool = PlacemakerTool(mod);
            if (request.Path == "/placemaker/editor" && request.Method == "GET")
            {
                request.Query.TryGetValue("panel", out string panel);
                if (panel == null || panel == "state") return BridgeResponse.Json(EditorState(tool, mod));
                if (panel == "intersection" || panel == "indicators") return EditorIndicators(panel, mod, tool);
                if (panel == "selection")
                {
                    var shape = PmProjectApi.Read(tool, "Shape");
                    var ring = shape == null ? null : (float3[])PmProjectApi.Read(shape, "Ring");
                    return BridgeResponse.Json(new { revision = PmEditorRevision(tool),
                        points = ring?.Select(p => new { x = p.x, z = p.z }).ToArray(),
                        markers = ((IEnumerable)PmProjectApi.Call(tool, "SuiteMarkers")).Cast<object>().Select(item =>
                        {
                            float3 p = (float3)PmProjectApi.Read(item, "Item1");
                            return new { x = p.x, z = p.z, kind = PmProjectApi.Text(item, "Item2"), path = PmProjectApi.Text(item, "Item3") };
                        }).ToArray() });
                }
                // Read the same bounded JSON models as the current in-game panel.
                string binding = panel switch
                {
                    "ui" => "_state", "design" => "_design", "summary" => "_summary", "managed" => "_managed",
                    "block" => "_blockCard", "studio" => "_studio", "decals" => "_decals", "site" => "_sitePlan",
                    "parking" => "_carParks", "announcements" => "_dismissedAnnouncements", "catalog" => "_catalog",
                    "assets" => "_assets", "palettes" => "_housePalettes", "housePreviews" => "_housePreviews", _ => null
                };
                if (binding == null) return BridgeResponse.Error(400, "unknown editor panel");
                var ui = World.GetExistingSystemManaged(PmProjectApi.TypeOf(mod, "Game.UI.PlacemakerUISystem"));
                string json = ui == null ? null : ReadBinding<string>(ui, binding);
                if (string.IsNullOrEmpty(json) || json == "null") return BridgeResponse.Error(409, "open the requested panel first");
                if (json.Length > 1024 * 1024) return BridgeResponse.Error(413, "panel too large, use a dedicated catalog tool");
                return BridgeResponse.Json(new { panel, revision = PmEditorRevision(tool), data = JToken.Parse(json) });
            }
            if (request.Path != "/build/placemaker/editor" || request.Method != "POST" || request.Query.Count != 0)
                return BridgeResponse.Error(405, "send editor changes via JSON POST");
            var input = new EditorInput();
            try
            {
                input.Parse(request.Body);
                if (input.Revision != null && input.Revision != PmEditorRevision(tool))
                    return BridgeResponse.Error(409, "editor changed, inspect the current revision");
                if (GridToolsBusy() || ((bool)PmProjectApi.Read(PmProjectApi.Build(mod), "Busy") && input.Action != "cancelBuild"))
                    return BridgeResponse.Error(409, "a construction operation is in progress");
                Action apply = EditorAction(input, mod, tool);
                input.CheckKeys();
                if (!input.DryRun) apply();
                return BridgeResponse.Json(new { action = input.Action, dryRun = input.DryRun, dispatched = !input.DryRun,
                    state = EditorState(tool, mod), note = "Panel refresh and planning can continue over several frames. Read the editor state again before building." });
            }
            catch (Exception ex) when (ex is ArgumentException || ex is JsonException || ex is OverflowException)
            {
                return BridgeResponse.Error(400, ex.Message);
            }
            catch (InvalidOperationException ex) { return BridgeResponse.Error(409, ex.Message); }
        }

        private Action EditorAction(EditorInput input, Assembly mod, object tool)
        {
            bool active = (bool)PmProjectApi.Read(tool, "IsActive");
            void Call(string name, params object[] args) => PmProjectApi.Call(tool, name, args);
            Action Flag(string name)
            {
                bool on = input.Flag("on");
                return () => Call(name, on);
            }
            if (input.Action == "open")
            {
                if (!active && World.GetExistingSystemManaged<ToolSystem>().activeTool?.GetType().Name != "DefaultToolSystem")
                    throw new InvalidOperationException("finish the active game tool before opening Placemaker");
                return () => { if (!active) Call("Toggle"); };
            }
            if (input.Action == "openRoadPaint")
            {
                if (!active && World.GetExistingSystemManaged<ToolSystem>().activeTool?.GetType().Name != "DefaultToolSystem" &&
                    !(bool)tool.GetType().GetProperty("RoadToolActive", EditorPrivate).GetValue(tool))
                    throw new InvalidOperationException("finish the active game tool first");
                var open = tool.GetType().GetMethod("OpenFromMenu", EditorPrivate);
                object target = Enum.Parse(open.GetParameters()[0].ParameterType, "RoadPaint");
                return () => open.Invoke(tool, new[] { target });
            }
            if (!active) throw new InvalidOperationException("open the Placemaker editor first");
            switch (input.Action)
            {
                case "close": return () => Call("Close");
                case "undo":
                case "redo":
                    bool undo = input.Action == "undo";
                    if (!(bool)PmProjectApi.Read(tool, undo ? "CanUndo" : "CanRedo"))
                        throw new InvalidOperationException("no matching editor history");
                    return () => Call(undo ? "Undo" : "Redo");
                case "stage":
                    string name = input.Choice("stage", "area", "design", "review", "manage");
                    object stage = Enum.Parse(PmProjectApi.TypeOf(mod, "Core.Tool.ToolStage"), name, true);
                    if (!(bool)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.StageMachine"), "CanGoTo",
                        stage, PmProjectApi.Call(tool, "Facts"))) throw new InvalidOperationException("stage not reachable");
                    return () => Call("GoToStage", stage);
                case "panel": return Flag("SetPanelCollapsed");
                case "guide": return Flag("SetGuideOpen");
                case "snapping": return Flag("SetSnapping");
                case "keepArea": return Flag("SetKeepArea");
                case "ungrouped": return Flag("SetBuildUngrouped");
                case "selectOver":
                    if (!(bool)PmProjectApi.Read(tool, "SelectOverAvailable")) throw new InvalidOperationException("select-over unavailable");
                    return Flag("SetSelectOver");
                case "anarchy":
                    if (!(bool)PmProjectApi.Read(tool, "AnarchyAvailable")) throw new InvalidOperationException("Anarchy is not active");
                    input.RequireConfirmation();
                    return Flag("SetAnarchy");
                case "view":
                case "snap":
                    bool view = input.Action == "view";
                    string option = view ? input.Choice("id", "underground", "markers", "zoneGrid") : input.Text("id");
                    if (!view && (int)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.SnapOptions"), "BitOf", option) == 0)
                        throw new ArgumentException("unknown snap option");
                    bool on = input.Flag("on");
                    return () => Call(view ? "SetView" : "SetSnapOption", option, on);
                case "preview":
                    string mode = input.Choice("mode", "sketch", "ghost");
                    return () => Call("SetPreviewMode", mode);
                case "resetLegend": return () => Call("ResetLegend");
                case "legend":
                    string id = input.Text("id");
                    bool visible = input.Flag("visible");
                    return () => Call("SetLegendVisible", id, visible);
                case "hoverLegend":
                case "hoverAudit":
                    string item = input.Text("id", "");
                    return () => Call(input.Action == "hoverLegend" ? "HoverLegend" : "HoverAudit", item);
                case "locate":
                    float2 at = input.Position();
                    float altitude = (float)PmProjectApi.Call(tool, "GroundAt", at);
                    return () => Call("Locate", at.x, altitude, at.y);
                default: return EditorExtra(input, mod, tool) ?? EditorSelection(input, mod, tool);
            }
        }
    }
}
