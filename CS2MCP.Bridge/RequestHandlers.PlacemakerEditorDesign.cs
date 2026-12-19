using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private Action EditorDesign(EditorInput input, Assembly mod, object tool)
        {
            void Call(string name, params object[] args) => PmProjectApi.Call(tool, name, args);
            object recipe = PmProjectApi.Read(tool, "CurrentRecipe");
            switch (input.Action)
            {
                case "endMarkers": return () => Call("ExitMarkerMode");
                case "endTouches": return () => Call("ExitTouchMode");
                case "endPreview": return () => Call("EndPreview");
                case "refresh": return () => Call("PlanAgain");
                case "acknowledgePermanent":
                    bool ack = input.Flag("on");
                    if (ack) input.RequireConfirmation();
                    return () => Call("AcknowledgePermanent", ack);
                case "cancelBuild":
                case "primary":
                case "buildAndClose":
                    var info = PmProjectApi.Call(tool, "SuitePrimaryInfo");
                    string kind = PmProjectApi.Text(info, "Item1");
                    bool cancel = (bool)PmProjectApi.Read(tool, "Building");
                    if (!(bool)PmProjectApi.Read(info, "Item2") || ((input.Action == "cancelBuild") != cancel))
                        throw new InvalidOperationException("action unavailable: " + kind + " " + PmProjectApi.Text(info, "Item3"));
                    if (input.Action == "buildAndClose" && kind != "build" && kind != "finishEdit")
                        throw new InvalidOperationException("review the plan before building");
                    if (kind != "toDesign" && kind != "toReview" && kind != "placeMarkers")
                    {
                        input.RequireConfirmation();
                        if (!input.DryRun && input.Revision == null)
                            throw new ArgumentException("supply the revision from the editor preview");
                        if (recipe != null && PmNeedsPlatter(PmProjectApi.Read(recipe, "Root")) && !CanUsePlatter(mod))
                            throw new InvalidOperationException(PlatterRequired);
                        // Building work must still go through the mod's normal checks.
                        if (!cancel && ((bool)PmProjectApi.Read(tool, "Planning") ||
                            (bool)PmProjectApi.Read(tool, "PlanStale")))
                            throw new InvalidOperationException("wait for the current plan to finish");
                    }
                    return () =>
                    {
                        Call(input.Action == "buildAndClose" ? "BuildAndClose" : "Primary");
                        if ((bool)PmProjectApi.Read(tool, "Building")) m_GeneratedBuildingsPending = true;
                    };
                case "parkStats":
                case "parkVanilla":
                    bool on = input.Flag("on");
                    return () => Call(input.Action == "parkStats" ? "SetParkStatsEnabled" : "SetParkStatsKeepVanilla", on);
                case "parkStat":
                case "resetParkStat":
                    string stat = input.Text("id");
                    if (!PmParkInput.Limits.TryGetValue(stat, out var range)) throw new ArgumentException("unknown park statistic");
                    if (input.Action == "resetParkStat") return () => Call("ResetParkStat", stat);
                    JToken value = input.Take("value");
                    if (!MaterialInput.Numeric(value, range.min, range.max) ||
                        Math.Abs(Math.IEEERemainder((double)value - range.min, range.step)) > 0.0001)
                        throw new ArgumentException("invalid park stat range or step");
                    return () => Call("SetParkStat", stat, value.ToString(Formatting.None));
                case "selectPreset":
                    string layerId = input.Text("layer");
                    string presetId = input.Text("preset");
                    if (!(bool)PmProjectApi.Call(PmDesignPresets(mod), "Exists", layerId, presetId))
                        throw new ArgumentException("unknown preset");
                    if (layerId == "platter" && !CanUsePlatter(mod)) throw new InvalidOperationException(PlatterRequired);
                    return () => Call("SelectPreset", layerId, presetId);
            }
            if (recipe == null) throw new InvalidOperationException("choose a recipe first");
            string path = input.Step();
            object step = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipePaths"), "Resolve", recipe, path);
            if (step == null) throw new ArgumentException("unknown recipe step");
            object gen = PmProjectApi.Generator(mod, PmProjectApi.Text(step, "Layer"));
            object copy = PmProjectApi.Call(recipe, "Clone");
            switch (input.Action)
            {
                case "focus": return () => Call("FocusStep", path);
                case "randomize": return () => Call("Randomize", path);
                case "reset": return () => Call("ResetStep", path);
                case "removeStep":
                    if (path == "0") throw new ArgumentException("cannot remove the root");
                    return () => Call("RemoveStep", path);
                case "moveStep":
                    int delta = input.Integer("delta", -1, 1);
                    if (delta == 0 || string.IsNullOrEmpty((string)PmProjectApi.Call(PmProjectApi.Read(tool, "Editor"),
                        "MoveStep", copy, path, delta))) throw new ArgumentException("step cannot move that way");
                    return () => Call("MoveStep", path, delta);
                case "setStepEnabled":
                    bool enabled = input.Flag("on");
                    if (enabled)
                    {
                        PmProjectApi.Call(PmProjectApi.Read(tool, "Editor"), "SetEnabled", copy, path, true);
                        if (PmNeedsPlatter(PmProjectApi.Read(copy, "Root")) && !CanUsePlatter(mod))
                            throw new InvalidOperationException(PlatterRequired);
                    }
                    return () => Call("SetStepEnabled", path, enabled);
                case "target":
                    string target = input.Text("target", "");
                    if (path == "0") throw new ArgumentException("select a child step");
                    var parent = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipePaths"),
                        "Resolve", recipe, path.Substring(0, path.LastIndexOf('/')));
                    if (target.Length != 0 && !PmProjectApi.Items(PmProjectApi.Generator(mod,
                        PmProjectApi.Text(parent, "Layer")), "Emits").Contains(target))
                        throw new ArgumentException("target not emitted by the parent");
                    return () => Call("SetStepTarget", path, target);
                case "addLayer":
                case "feature":
                    string layer = input.Text("layer");
                    var edit = new JObject { ["layer"] = layer, ["path"] = path };
                    bool feature = input.Action == "feature";
                    edit["action"] = feature ? "feature" : "add";
                    if (feature) edit["enabled"] = input.Flag("on");
                    else edit["target"] = input.Text("target", "");
                    var check = new BridgeRequest();
                    check.Query["layers"] = new JArray(edit).ToString(Formatting.None);
                    string issue = PlacemakerLayers(check, mod, copy, 1);
                    if (issue != null) throw new ArgumentException(issue);
                    if (PmNeedsPlatter(PmProjectApi.Read(copy, "Root")) && !CanUsePlatter(mod))
                        throw new InvalidOperationException(PlatterRequired);
                    if (feature) return () => Call("SetFeature", path, layer, (bool)edit["enabled"]);
                    return () => Call("AddLayer", path, layer, (string)edit["target"]);
                case "overrideRegion":
                    string key = input.Text("region");
                    string replacement = input.Text("layer", "");
                    if (replacement != "" && PmProjectApi.Generator(mod, replacement) == null)
                        throw new ArgumentException("unknown region generator");
                    if (replacement == "platter" && !CanUsePlatter(mod)) throw new InvalidOperationException(PlatterRequired);
                    return () => Call("OverrideRegion", path, key, replacement);
                case "applyPreset":
                    string preset = input.Text("preset");
                    string problem = PmApplyDesignPreset(mod, copy, path, preset);
                    if (problem != null) throw new ArgumentException(problem);
                    if (PmNeedsPlatter(PmProjectApi.Read(copy, "Root")) && !CanUsePlatter(mod))
                        throw new InvalidOperationException(PlatterRequired);
                    return () => Call("ApplyPreset", path, preset);
                case "unlock":
                case "setValue":
                case "previewValue":
                    string control = input.Text("id");
                    if (input.Action == "unlock")
                    {
                        if (!PmProjectApi.Items(gen, "Controls").Any(c => PmProjectApi.Text(c, "Id") == control))
                            throw new ArgumentException("unknown control");
                        return () => Call("UnlockValue", path, control);
                    }
                    JToken supplied = input.Take("value");
                    var settings = new JObject { [control] = supplied };
                    string invalid = PmProjectSettings(mod, copy, settings.ToString(Formatting.None), out _, path);
                    if (invalid != null) throw new ArgumentException(invalid);
                    return () => Call(input.Action == "setValue" ? "SetValue" : "PreviewValue", path, control, supplied.ToString(Formatting.None));
                case "startMarkers":
                case "markerKind":
                case "clearMarkers":
                    string marker = input.Text("kind");
                    if (!PmMarkerKinds(mod, gen).Any(m => PmProjectApi.Text(m, "Kind") == marker))
                        throw new ArgumentException("unknown marker kind");
                    if (PmProjectApi.Read(tool, "Shape") == null) throw new InvalidOperationException("select a boundary first");
                    string verb = input.Action == "startMarkers" ? "StartMarkers" : input.Action == "markerKind" ? "SetMarkerKind" : "ClearMarkers";
                    return () => Call(verb, path, marker);
                case "moveMarker":
                case "removeMarker":
                case "crosswalk":
                    var markers = (IList)PmProjectApi.Read(step, "Markers");
                    int index = input.Integer("index", 0, markers.Count - 1);
                    if (input.Action == "crosswalk")
                    {
                        bool crossing = input.Flag("on");
                        return () => Call("SetMarkerCrosswalk", path, index, crossing);
                    }
                    return () => Call(input.Action == "moveMarker" ? "MoveMarker" : "RemoveMarker", path, index);
                case "touchKind":
                case "clearTouches":
                    string touch = input.Text("kind");
                    if (!PmProjectApi.Items(gen, "Controls").Any(c => PmProjectApi.Text(c, "Kind") == "Touches"
                        && PmProjectOptions(c).Contains(touch))) throw new ArgumentException("unknown touch kind");
                    return () => Call(input.Action == "touchKind" ? "SetTouchKind" : "ClearTouches", path, touch);
                default: throw new ArgumentException("unknown editor action");
            }
        }
    }
}
