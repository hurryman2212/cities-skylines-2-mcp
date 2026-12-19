using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private object EditorUi(Assembly mod) => World.GetExistingSystemManaged(
            PmProjectApi.TypeOf(mod, "Game.UI.PlacemakerUISystem")) ??
            throw new InvalidOperationException("Placemaker UI unavailable");

        private static IEnumerable<object> EditorLegs(object tool) =>
            ((IEnumerable)PmProjectApi.Call(tool, "PickLegs")).Cast<object>();

        private BridgeResponse EditorIndicators(string panel, Assembly mod, object tool)
        {
            var ui = EditorUi(mod);
            if (panel == "intersection")
            {
                float2 failure = (float2)ReadBinding<object>(ui, "_intersectionFailure");
                return BridgeResponse.Json(new
                {
                    revision = PmEditorRevision(tool), picking = PmProjectApi.Read(tool, "PickLand"),
                    hover = PmProjectApi.Text(tool, "HoverLeg"), failure = new { x = failure.x, z = failure.y },
                    legs = EditorLegs(tool).Select(leg =>
                    {
                        var p = (float3)PmProjectApi.Read(leg, "At");
                        return new { id = PmProjectApi.Text(leg, "Letter"), name = PmProjectApi.Text(leg, "Name"),
                            pick = PmProjectApi.Read(leg, "Pick"), incoming = PmProjectApi.Read(leg, "In"),
                            outgoing = PmProjectApi.Read(leg, "Out"), x = p.x, z = p.z };
                    }).ToArray()
                });
            }
            return BridgeResponse.Json(new { roadToolActive = ReadBinding<object>(ui, "_roadToolActive"),
                outgrowProgress = ReadBinding<object>(ui, "_outgrowProgress"),
                slope = ReadBinding<object>(ui, "_studioSlope"), guideOffered = ReadBinding<object>(ui, "_guideOffered"),
                popupAction = ReadBinding<string>(ui, "_popupAction") });
        }

        private static void EditorConfirm(EditorInput input)
        {
            input.RequireConfirmation();
            if (!input.DryRun && string.IsNullOrEmpty(input.Revision))
                throw new ArgumentException("provide the current editor revision");
        }

        private Action EditorExtra(EditorInput input, Assembly mod, object tool)
        {
            void Call(string method, params object[] args) => PmProjectApi.Call(tool, method, args);
            switch (input.Action)
            {
                case "studio":
                case "decals":
                    bool on = input.Flag("on");
                    if (input.Action == "studio") return () =>
                    {
                        Call("SetStudioMode", on);
                        Call("Studio", "open", on ? "true" : "false", "");
                    };
                    object maker = PmProjectApi.Read(mod.GetType(Maker + "DecalsPanel", true), "Instance");
                    return () => PmProjectApi.Call(maker, "Handle", World, "open", on ? "true" : "false", "");
                case "perimeterNode":
                    if (PmProjectApi.Text(tool, "Mode") != "Perimeter" || PmProjectApi.Text(tool, "Stage") != "Area")
                        throw new InvalidOperationException("select perimeter mode at the area stage");
                    if (!TryParseEntityRef(input.Text("record"), out var node) || !EntityManager.Exists(node)
                        || !EntityManager.HasComponent<Game.Net.Node>(node) || EntityManager.HasComponent<Game.Common.Deleted>(node)
                        || EntityManager.HasComponent<Game.Tools.Temp>(node))
                        throw new ArgumentException("choose a live network node");
                    float3 at = EntityManager.GetComponentData<Game.Net.Node>(node).m_Position;
                    return () => EditorStroke(tool, "UpdatePerimeter", new[] { at }, false, node);
                case "touch":
                case "placeMarker":
                    bool marker = input.Action == "placeMarker";
                    if (PmProjectApi.Text(tool, marker ? "MarkerKind" : "TouchKind") == "" ||
                        PmProjectApi.Read(tool, "Shape") == null)
                        throw new InvalidOperationException("select a shape and matching marker or touch mode first");
                    float2 p = input.Position();
                    return () => EditorStroke(tool, marker ? "UpdateMarkers" : "UpdateTouches",
                        new[] { new float3(p.x, 0, p.y) });
                case "pickRoads": return EditorRoads(input, mod, tool);
                case "intersection":
                    if (!(bool)PmProjectApi.Read(tool, "PickLand")) throw new InvalidOperationException("choose intersection first");
                    string verb = input.Choice("verb", "hoverLeg", "removeLeg", "clear", "fitExits");
                    string leg = verb == "removeLeg" ? input.Text("id") : verb == "hoverLeg" ? input.Text("id", "") : "";
                    if (leg.Length != 0 && !EditorLegs(tool).Any(l => PmProjectApi.Text(l, "Letter") == leg &&
                        (verb != "removeLeg" || (int)PmProjectApi.Read(l, "Pick") >= 0)))
                        throw new ArgumentException("choose an available leg");
                    return () => Call("Intersection", verb, leg, "");
                case "block":
                    string op = input.Choice("verb", "close", "pick", "taller", "lower", "redraw", "swap", "lock", "design", "reset", "move");
                    if (op == "pick")
                    {
                        string block = input.Text("id");
                        return () =>
                        {
                            if (!(bool)PmProjectApi.Call(tool, "PickBlockById", block))
                                throw new InvalidOperationException("unknown development block");
                        };
                    }
                    if (op != "close" && PmProjectApi.Text(tool, "PickedBlockId") == "")
                        throw new InvalidOperationException("pick a block first");
                    string design = op == "design" ? string.Join(";", EditorHouseDesign(input, mod, false)
                        .Properties().Select(v => v.Name + "=" + (string)v.Value)) : "";
                    return () => Call("BlockVerb", op, design, "");
                case "housePreview":
                    string key = input.Text("id", null, 80);
                    string style = input.Text("style");
                    if (!PmPaletteCatalog(PmProjectApi.TypeOf(mod, "Game.Buildings.HousePaletteStore"))["styles"]
                        .Values<string>().Contains(style)) throw new ArgumentException("unknown house style");
                    var spec = new JObject { ["style"] = style, ["floors"] = input.Integer("floors", 1, 4),
                        ["seed"] = input.Integer("seed", 1, 1000000) };
                    if (input.Args["design"] != null) spec["design"] = EditorHouseDesign(input, mod, true);
                    return () => PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Game.Buildings.HousePreviews"),
                        "Ask", key, spec.ToString(Formatting.None));
                case "requestAssets":
                    string category = input.Text("id");
                    if (!PmProjectApi.TypeOf(mod, "Core.AssetCategories").GetFields(BindingFlags.Public | BindingFlags.Static)
                        .Any(f => f.IsLiteral && Equals(f.GetValue(null), category)))
                        throw new ArgumentException("unknown asset category");
                    object ui = EditorUi(mod);
                    return () => ui.GetType().GetMethod("RequestAssets", EditorPrivate).Invoke(ui, new object[] { category });
                case "dismissAnnouncement":
                case "popupHandled":
                case "guideOffered":
                    return EditorHistory(input, mod);
                case "photo": return EditorPhoto(input, mod, tool);
                case "saveRecipeAs":
                case "deleteRecipe":
                case "saveAsDefault":
                case "savePreset":
                case "savePresetAs":
                case "renamePreset":
                case "deletePreset":
                case "exportPresets":
                    return EditorLibrary(input, mod, tool);
                default: return null;
            }
        }

        private static JObject EditorHouseDesign(EditorInput input, Assembly mod, bool preview)
        {
            string[] keys = (string[])PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Core.Layers.Buildings.BuildingEdits"), "DesignKeys");
            if (!(input.Take("design") is JObject values) || values.Properties().Any(p => !keys.Contains(p.Name)
                || (preview && p.Name == "facade") || p.Value.Type != JTokenType.String
                || ((string)p.Value).Length < 1 || ((string)p.Value).Length > 16
                || ((string)p.Value).Any(c => !char.IsLetterOrDigit(c) && c != '#' && c != '-')))
                throw new ArgumentException("unknown or invalid house design choice");
            return values;
        }

        private Action EditorHistory(EditorInput input, Assembly mod)
        {
            object ui = EditorUi(mod);
            string id = input.Text("id");
            if (input.Action == "popupHandled")
            {
                if (id != ReadBinding<string>(ui, "_popupAction")) throw new InvalidOperationException("popup changed");
                object binding = ui.GetType().GetField("_popupAction", EditorPrivate).GetValue(ui);
                return () => PmProjectApi.Call(binding, "Update", "");
            }
            EditorConfirm(input);
            if (input.Action == "guideOffered")
            {
                var guides = PmProjectApi.TypeOf(mod, "Game.UI.GuideOffers");
                if ((int)PmProjectApi.Call(guides, "Bit", id) == 0) throw new ArgumentException("unknown guide");
                return () =>
                {
                    PmProjectApi.Call(guides, "Mark", id);
                    ui.GetType().GetMethod("PushGuide", EditorPrivate).Invoke(ui, null);
                };
            }
            if (id.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_' && c != '.'))
                throw new ArgumentException("invalid announcement ID");
            var history = (ISet<string>)ui.GetType().GetField("_dismissed", EditorPrivate).GetValue(ui);
            return () =>
            {
                if (history.Add(id)) ui.GetType().GetMethod("PublishAnnouncementHistory", EditorPrivate).Invoke(ui, null);
            };
        }

        private Action EditorPhoto(EditorInput input, Assembly mod, object tool)
        {
            string op = input.Choice("verb", "start", "stop", "place", "lines", "aim", "shoot", "go");
            if (op != "start" && !(bool)PmProjectApi.Read(tool, "PhotoOn"))
                throw new InvalidOperationException("start photo mode first");
            string layer = "", preset = "";
            if (op == "go" || op == "place" || op == "shoot")
            {
                EditorConfirm(input);
                if (op == "go")
                {
                    layer = input.Text("layer");
                    preset = input.Text("preset", "");
                    if (PmProjectApi.Generator(mod, layer) == null || (preset.Length != 0 &&
                        !(bool)PmProjectApi.Call(PmDesignPresets(mod), "Exists", layer, preset)))
                        throw new ArgumentException("choose an installed layer and preset");
                    if (layer == "platter" && !CanUsePlatter(mod)) throw new InvalidOperationException(PlatterRequired);
                }
            }
            if (op == "place")
            {
                var center = input.Position();
                return () =>
                {
                    PmProjectApi.Call(tool, "Photo", "place", "", "");
                    EditorStroke(tool, "UpdatePhotoPick", new[] { new float3(center.x, 0, center.y) });
                };
            }
            return () => PmProjectApi.Call(tool, "Photo", op, layer, preset);
        }

        private Action EditorLibrary(EditorInput input, Assembly mod, object tool)
        {
            EditorConfirm(input);
            void Call(string method, params object[] args) => PmProjectApi.Call(tool, method, args);
            string Name()
            {
                string name = input.Text("name", null, 60);
                if (name.Trim() != name || name.IndexOfAny("<>/\\:\"|?*".ToCharArray()) >= 0 || name == "." || name == "..")
                    throw new ArgumentException("invalid library name");
                return name;
            }
            if (input.Action == "exportPresets") return () => Call("ExportPresets");
            if (input.Action == "deleteRecipe")
            {
                string id = input.Text("id");
                var entry = PmProjectApi.Call(PlacemakerRecipeStore(mod), "Find", id);
                if (entry == null || !(bool)PmProjectApi.Read(entry, "Custom"))
                    throw new ArgumentException("choose an existing custom recipe");
                return () => Call("DeleteRecipe", id);
            }
            object store = PmDesignPresets(mod);
            if (input.Action == "deletePreset" || input.Action == "renamePreset")
            {
                string type = input.Text("layer"), id = input.Text("preset");
                object found = PmProjectApi.Call(store, "Find", type, id);
                if (found == null) throw new ArgumentException("choose an existing user preset or override");
                if (input.Action == "deletePreset") return () => Call("DeletePreset", type, id);
                if ((bool)PmProjectApi.Read(found, "IsOverride")) throw new ArgumentException("cannot rename an override");
                string name = Name();
                return () => Call("RenamePreset", type, id, name);
            }
            object recipe = PmProjectApi.Read(tool, "CurrentRecipe");
            if (recipe == null) throw new InvalidOperationException("choose a recipe first");
            if (input.Action == "saveRecipeAs")
            {
                string name = Name();
                return () => Call("SaveRecipeAs", name);
            }
            string path = input.Step();
            object step = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipePaths"), "Resolve", recipe, path);
            if (step == null) throw new ArgumentException("unknown recipe step");
            if (input.Action == "saveAsDefault") return () => Call("SaveAsDefault", path);
            if (input.Action == "savePresetAs")
            {
                string name = Name();
                return () => Call("SavePresetAs", path, name);
            }
            string preset = input.Text("preset");
            if (!(bool)PmProjectApi.Call(store, "Exists", PmProjectApi.Text(step, "Layer"), preset))
                throw new ArgumentException("unknown preset for this layer");
            return () => Call("SavePreset", path, preset);
        }
    }
}
