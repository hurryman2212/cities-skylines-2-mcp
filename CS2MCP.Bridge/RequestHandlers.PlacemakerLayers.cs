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
        private static object[] PmLayerFeatures(Assembly mod, object generator)
        {
            var features = (IEnumerable)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.Features"), "Of", generator);
            return features.Cast<object>().Select(f => new
            {
                layer = PmProjectApi.Text(f, "Layer"), target = PmProjectApi.Text(f, "Target"),
                defaultOn = PmProjectApi.Read(f, "DefaultOn"), options = PmProjectApi.Read(f, "Options")
            }).ToArray();
        }

        internal static bool PmValidStep(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > 32) return false;
            string[] parts = path.Split('/');
            return parts.Length <= 6 && parts[0] == "0" && parts.Skip(1).All(part =>
                part.Length > 0 && part.Length <= 3 && part.All(c => c >= '0' && c <= '9'));
        }

        // Edit a per-request clone. Nothing is saved to the player's recipe library.
        private string PlacemakerLayers(BridgeRequest request, Assembly mod, object recipe, uint seed)
        {
            if (!request.Query.TryGetValue("layers", out string raw)) return null;
            JArray layers;
            try { layers = JArray.Parse(raw, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }); }
            catch (JsonException) { return "layers must be an array of layer operations"; }
            if (layers.Count == 0 || layers.Count > 24) return "provide 1..24 layer operations";
            object editor = PmProjectApi.Read(PlacemakerTool(mod), "Editor");
            Type paths = PmProjectApi.TypeOf(mod, "Core.Tool.RecipePaths");
            foreach (JToken token in layers)
            {
                if (!(token is JObject edit) || edit["action"]?.Type != JTokenType.String
                    || edit.Properties().Any(p => p.Name == "settings" ? p.Value.Type != JTokenType.Object :
                        p.Name == "enabled" ? p.Value.Type != JTokenType.Boolean :
                        !new[] { "action", "path", "layer", "target", "preset" }.Contains(p.Name) || p.Value.Type != JTokenType.String))
                    return "invalid layer operation";
                string path = (string)edit["path"] ?? "0";
                if (!PmValidStep(path)) return "expected a layer path such as 0 or 0/1";
                object current = PmProjectApi.Call(paths, "Resolve", recipe, path);
                if (current == null) return $"unknown layer path '{path}'";
                string layer = (string)edit["layer"];
                object parent = PmProjectApi.Generator(mod, PmProjectApi.Text(current, "Layer"));
                uint next = unchecked(++seed);
                switch ((string)edit["action"])
                {
                    case "feature":
                        if (layer == null || edit["enabled"] == null || edit.Count > (edit["path"] == null ? 3 : 4))
                            return "feature needs layer and enabled";
                        if (PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.Features"), "Find", parent, layer) == null)
                            return $"unsupported feature '{layer}' on '{path}'";
                        PmProjectApi.Call(editor, "SetFeature", recipe, path, layer, (bool)edit["enabled"], next);
                        continue;
                    case "add":
                        object child = layer == null ? null : PmProjectApi.Generator(mod, layer);
                        if (child == null) return "add needs a child layer ID from cs2_placemaker_types";
                        string target = (string)edit["target"] ?? "";
                        var accepts = PmProjectApi.Items(child, "Accepts").ToArray();
                        bool split = PmProjectApi.Text(parent, "Kind") == "Split";
                        if (PmProjectApi.Text(child, "Kind") == "Fill" &&
                            (target == "" || (!split && !accepts.Contains(target))))
                            return "nested fills require a compatible region or split part";
                        if (target != "" && (!PmProjectApi.Items(parent, "Emits").Contains(target)
                            || (!split && accepts.Length > 0 && !accepts.Contains(target))))
                            return "layer target must appear in the parent emits and child accepts lists";
                        path = (string)PmProjectApi.Call(editor, "AddLayer", recipe, path, layer, target, next);
                        if (path == null) return "Placemaker could not add the layer";
                        break;
                    case "configure":
                        if (layer != null || edit["target"] != null) return "configure uses an existing step path";
                        break;
                    case "remove":
                        if (edit.Count != 2 || !(bool)PmProjectApi.Call(editor, "RemoveStep", recipe, path))
                            return "remove requires a child path only";
                        continue;
                    default: return "expected feature, add, configure or remove";
                }
                object step = PmProjectApi.Call(paths, "Resolve", recipe, path);
                if (edit["enabled"] != null && (bool)PmProjectApi.Read(step, "Enabled") != (bool)edit["enabled"])
                    PmProjectApi.Call(editor, "SetEnabled", recipe, path, (bool)edit["enabled"]);
                if (edit["preset"] != null)
                {
                    string presetError = PmApplyDesignPreset(mod, recipe, path, (string)edit["preset"]);
                    if (presetError != null) return presetError;
                }
                string problem = PmProjectSettings(mod, recipe, edit["settings"]?.ToString(Formatting.None), out _, path);
                if (problem != null) return problem;
            }
            return null;
        }
    }
}
