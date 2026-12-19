using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Only data from a Placemaker recipe step crosses the bridge. Asset
        // locations, filenames, custom JSON type hints and clipboard contents
        // are never accepted as design inputs.
        private const int PmDesignLimit = 1024 * 1024;
        private const string PmReceiptKey = "CS2MCP.Placemaker.DesignReceipts.v1";

        // Handler assemblies can reload without the game restarting. Keep only
        // BCL strings in this AppDomain, never references to an old mod or world.
        private static Dictionary<string, string> PmDesignReceipts()
        {
            if (AppDomain.CurrentDomain.GetData(PmReceiptKey) is Dictionary<string, string> entries) return entries;
            var created = new Dictionary<string, string>(StringComparer.Ordinal);
            AppDomain.CurrentDomain.SetData(PmReceiptKey, created);
            return created;
        }

        private static bool PmDesignId(JToken token) => token?.Type == JTokenType.String &&
            !string.IsNullOrWhiteSpace((string)token) && ((string)token).Length <= 128 &&
            !((string)token).Any(char.IsControl);

        private static bool PmDesignSeed(JToken value) => value?.Type == JTokenType.Integer &&
            uint.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out _);

        internal static string PmDesignReadBody(string body, out JObject args)
        {
            args = null;
            if (string.IsNullOrWhiteSpace(body) || Encoding.UTF8.GetByteCount(body) > PmDesignLimit)
                return "provide a design JSON body up to 1 MiB";
            try
            {
                using var reader = new JsonTextReader(new StringReader(body))
                {
                    DateParseHandling = DateParseHandling.None, MaxDepth = 32
                };
                args = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) return "expected exactly one JSON object";
            }
            catch (JsonException) { return "invalid design JSON or duplicate field"; }
            if (args["kind"]?.Type != JTokenType.String || ((string)args["kind"] != "recipe" && (string)args["kind"] != "preset"))
                return "kind must be recipe or preset";
            if (args["dryRun"] != null && args["dryRun"].Type != JTokenType.Boolean) return "dryRun must be a boolean";
            if (args["action"]?.Type != JTokenType.String) return "supply action save, import or cleanup";
            string action = (string)args["action"];
            var allowed = new HashSet<string> { "action", "kind", "dryRun" };
            if (action == "cleanup")
            {
                allowed.UnionWith(new[] { "id", "type" });
                if (!PmDesignId(args["id"]) || !PmDesignId(args["type"])) return "cleanup requires the saved type and ID";
            }
            else
            {
                allowed.Add("name");
                if (!PmDesignId(args["name"])) return "a non-empty new name is required";
                string name = (string)args["name"];
                if (name.Trim() != name || name.Length > 60 || name.IndexOfAny(new[] { '<', '>', '/', '\\' }) >= 0)
                    return "name must be 1..60 characters without markup, path separators or surrounding spaces";
                if (action == "save")
                {
                    allowed.UnionWith(new[] { "recipe", "type", "preset", "seed", "settings", "layers", "edits" });
                    if ((args["type"] == null) == (args["recipe"] == null) || !PmDesignId(args["type"] ?? args["recipe"]))
                        return "choose one source type or recipe";
                    if (args["preset"] != null && !PmDesignId(args["preset"])) return "invalid preset";
                    if (args["seed"] != null && !PmDesignSeed(args["seed"])) return "invalid seed";
                    if (args["settings"] != null && !(args["settings"] is JObject)) return "settings must be an object";
                    if (args["layers"] != null && !(args["layers"] is JArray)) return "layers must be an array";
                    if (args["edits"] != null && (!(args["edits"] is JArray edits) || edits.Count > 24))
                        return "edits must be an array of up to 24 operations";
                }
                else if (action == "import")
                {
                    allowed.Add("data");
                    if (!(args["data"] is JObject data) || data.Count != 2 || data["formatVersion"]?.Type != JTokenType.Integer ||
                        data["formatVersion"].ToString() != "1" || !(data["root"] is JObject root))
                        return "expected portable data with formatVersion 1 and root";
                    int count = 0;
                    string problem = PmDesignCheckStep(root, 1, ref count);
                    if (problem != null) return problem;
                }
                else return "unknown design action";
            }
            return args.Properties().Any(p => !allowed.Contains(p.Name)) ? "unexpected design option" : null;
        }

        private static string PmDesignCheckStep(JObject step, int depth, ref int count)
        {
            if (depth > 6 || ++count > 128) return "design exceeds six levels or 128 steps";
            if (!PmDesignId(step["layer"])) return "each step needs a layer ID";
            foreach (var field in step.Properties())
            {
                switch (field.Name)
                {
                    case "layer": break;
                    case "seed": if (!PmDesignSeed(field.Value)) return "invalid step seed"; break;
                    case "enabled":
                        if (field.Value.Type != JTokenType.Boolean || (depth == 1 && !(bool)field.Value)) return "invalid enabled state";
                        break;
                    case "target": if (depth == 1 || !PmDesignId(field.Value)) return "invalid child target"; break;
                    case "locked":
                        if (!(field.Value is JArray locked) || locked.Count > 512 || !locked.All(PmDesignId))
                            return "invalid locked controls";
                        break;
                    case "settings":
                        if (!(field.Value is JObject settings) || settings.Count > 512) return "invalid settings";
                        foreach (var item in settings.Properties())
                        {
                            if (item.Value is JArray list)
                            {
                                if (list.Count > 128 || !list.All(v => v.Type == JTokenType.String && ((string)v).Length <= 1024))
                                    return "settings lists must contain at most 128 strings";
                            }
                            else if (item.Value.Type == JTokenType.Float || item.Value.Type == JTokenType.Integer)
                            {
                                if (!double.TryParse(item.Value.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                                    || double.IsNaN(n) || double.IsInfinity(n)) return "invalid numeric setting";
                            }
                            else if (item.Value.Type != JTokenType.Boolean &&
                                (item.Value.Type != JTokenType.String || ((string)item.Value).Length > 1024)) return "invalid setting value";
                        }
                        break;
                    case "children":
                        if (!(field.Value is JArray children)) return "invalid child layers";
                        foreach (var child in children)
                        {
                            if (!(child is JObject node)) return "expected a child step object";
                            string error = PmDesignCheckStep(node, depth + 1, ref count);
                            if (error != null) return error;
                        }
                        break;
                    default: return "unsupported step field. Exclude world markers, touches and region overrides";
                }
            }
            return null;
        }

        private object PmDesignPresets(Assembly mod) => PmProjectApi.Read(PlacemakerTool(mod), "Presets");

        // Match the native editor's choice of handler for shipped presets,
        // user overrides and the synthetic standard preset.
        private string PmApplyDesignPreset(Assembly mod, object recipe, string path, string preset)
        {
            object step = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipePaths"), "Resolve", recipe, path);
            if (step == null) return "unknown recipe step";
            string layer = PmProjectApi.Text(step, "Layer");
            object presets = PmDesignPresets(mod);
            if (!(bool)PmProjectApi.Call(presets, "Exists", layer, preset)) return "unknown preset for this layer";
            if (PmProjectApi.Call(presets, "Find", layer, preset) != null ||
                (bool)PmProjectApi.Call(presets, "IsTypeStandard", layer, preset))
            {
                uint seed = (uint)PmProjectApi.Read(step, "Seed");
                PmProjectApi.Call(presets, "Apply", step, preset, (Func<uint>)(() => unchecked(++seed)));
            }
            else PmProjectApi.Call(PmProjectApi.Read(PlacemakerTool(mod), "Editor"), "ApplyPreset", recipe, path, preset);
            if (path == "0") PmProjectApi.Set(recipe, "Style", preset);
            return null;
        }

        private static JObject PmDesignData(Assembly mod, object step)
        {
            object json = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipeJson"), "WriteStep", step);
            return new JObject { ["formatVersion"] = 1, ["root"] = JObject.Parse(json.ToString()) };
        }

        private BridgeResponse PmDesignRead(BridgeRequest request, Assembly mod, bool preset, string type, string id)
        {
            bool platter = CanUsePlatter(mod);
            if (type == "platter" && !platter) return BridgeResponse.Error(409, PlatterRequired);
            if (preset && string.IsNullOrEmpty(type)) return BridgeResponse.Error(400, "presets need a generator type");
            if (request.Query.Keys.Any(k => k != "action" && k != "kind" && k != "type" && k != "id"))
                return BridgeResponse.Error(400, "unexpected design query option");
            var items = new List<object>();
            if (preset)
            {
                object gen = PmProjectApi.Generator(mod, type);
                if (gen == null) return BridgeResponse.Error(404, "unknown preset layer");
                object presets = PmDesignPresets(mod);
                foreach (object view in (IEnumerable)PmProjectApi.Call(presets, "ViewsFor", gen))
                {
                    string key = PmProjectApi.Text(view, "Id");
                    if (!platter && PmNeedsPlatter(PmProjectApi.Call(presets, "Resolve", type, key))) continue;
                    if (id == null)
                    {
                        items.Add(new { type, id = key, name = PmProjectApi.Read(view, "Name"),
                            custom = PmProjectApi.Read(view, "Custom"), overridden = PmProjectApi.Read(view, "Overridden") });
                    }
                    else if (id == key)
                    {
                        object step = PmProjectApi.Call(presets, "Resolve", type, id);
                        if (step == null) break;
                        return BridgeResponse.Json(new { kind = "preset", type, id, data = PmDesignData(mod, step) });
                    }
                }
            }
            else
            {
                object store = PlacemakerRecipeStore(mod);
                if (store == null) return BridgeResponse.Error(409, "Placemaker recipes are loading");
                foreach (object entry in PmProjectApi.Items(store, "Entries"))
                {
                    object recipe = PmProjectApi.Read(entry, "Recipe");
                    object step = PmProjectApi.Read(recipe, "Root");
                    if (!platter && PmNeedsPlatter(step)) continue;
                    string layer = PmProjectApi.Text(step, "Layer");
                    if (type != null && type != layer) continue;
                    string key = PmProjectApi.Text(recipe, "Id");
                    if (id == null) items.Add(new { type = layer, id = key, name = PmProjectApi.Read(recipe, "Name"),
                        nameKey = PmProjectApi.Read(recipe, "NameKey"), custom = PmProjectApi.Read(entry, "Custom") });
                    else if (id == key) return BridgeResponse.Json(new { kind = "recipe", type = layer, id, data = PmDesignData(mod, step) });
                }
            }
            return id != null ? BridgeResponse.Error(404, "design not found")
                : BridgeResponse.Json(new { count = items.Count, items });
        }

        private string PmDesignEdits(Assembly mod, object recipe, JArray edits)
        {
            object editor = PmProjectApi.Read(PlacemakerTool(mod), "Editor");
            foreach (JToken value in edits)
            {
                if (!(value is JObject op) || !PmDesignId(op["action"]) || op["path"]?.Type != JTokenType.String
                    || !PmValidStep((string)op["path"])) return "each edit requires an action and layer path";
                string path = (string)op["path"];
                bool applied;
                switch ((string)op["action"])
                {
                    case "move":
                        if (op.Count != 3 || op["delta"]?.Type != JTokenType.Integer ||
                            (op["delta"].ToString() != "1" && op["delta"].ToString() != "-1")) return "move requires delta 1 or -1";
                        applied = PmProjectApi.Call(editor, "MoveStep", recipe, path, (int)op["delta"]) != null;
                        break;
                    case "unlock":
                        if (op.Count != 3 || !PmDesignId(op["control"])) return "unlock requires a locked control";
                        applied = (bool)PmProjectApi.Call(editor, "UnlockValue", recipe, path, (string)op["control"]);
                        break;
                    case "target":
                        if (op.Count != 3 || !PmDesignId(op["target"])) return "expected a child target";
                        applied = (bool)PmProjectApi.Call(editor, "SetTarget", recipe, path, (string)op["target"]);
                        break;
                    case "reset":
                        if (op.Count != 2) return "reset only accepts a path";
                        applied = (bool)PmProjectApi.Call(editor, "ResetStep", recipe, path);
                        break;
                    case "randomize":
                        if (op.Count != 3 || !PmDesignSeed(op["seed"])) return "randomize requires a seed";
                        applied = (bool)PmProjectApi.Call(editor, "Randomize", recipe, path, (uint)op["seed"]);
                        break;
                    default: return "unknown edit action";
                }
                if (!applied) return $"edit at '{path}' has no effect or is unavailable";
            }
            return null;
        }

        // Check imported IDs against the installed generators before the native
        // reader can substitute defaults or silently drop unsupported settings.
        private string PmDesignValidate(Assembly mod, JObject step, bool preset, object parent = null)
        {
            string id = (string)step["layer"];
            object gen = PmProjectApi.Generator(mod, id);
            if (gen == null) return $"unknown layer '{id}'";
            bool fill = PmProjectApi.Text(gen, "Kind") == "Fill";
            if (parent == null && !preset)
            {
                // A built-in recipe can use a hidden fill (notably buildings).
                // Only accept such roots if the mod itself ships a matching design.
                bool hidden = (bool)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.GeneratorRegistry"), "IsHidden", gen);
                if (!fill || (hidden && !PmProjectApi.Items(PlacemakerRecipeStore(mod), "Entries").Any(entry =>
                    !(bool)PmProjectApi.Read(entry, "Custom") &&
                    PmProjectApi.Text(PmProjectApi.Read(PmProjectApi.Read(entry, "Recipe"), "Root"), "Layer") == id)))
                    return "recipe must start with a standalone generator or a built-in recipe root";
            }
            if (parent != null)
            {
                string target = (string)step["target"] ?? "";
                object nativeFeature = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.Features"), "Find", parent, id);
                bool feature = nativeFeature != null && PmProjectApi.Text(nativeFeature, "Target") == target;
                var accepts = PmProjectApi.Items(gen, "Accepts").ToArray();
                bool split = PmProjectApi.Text(parent, "Kind") == "Split";
                bool compatible = target.Length == 0 ? !fill :
                    PmProjectApi.Items(parent, "Emits").Contains(target) &&
                    (split || (!fill && accepts.Length == 0) || accepts.Contains(target));
                if (!feature && !compatible)
                    return $"invalid target '{target}' for '{id}'";
            }
            var controls = PmProjectApi.Items(gen, "Controls").GroupBy(c => PmProjectApi.Text(c, "Id"))
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            if (step["locked"] is JArray locked && locked.Any(k => !controls.ContainsKey((string)k)))
                return $"unknown locked control on '{id}'";
            if (step["settings"] is JObject settings)
            {
                foreach (var setting in settings.Properties())
                {
                    if (!controls.TryGetValue(setting.Name, out object control)) return $"unknown control '{setting.Name}' on '{id}'";
                    string kind = PmProjectApi.Text(control, "Kind");
                    object value = PmProjectValue(kind, setting.Value, (double)PmProjectApi.Read(control, "Min"),
                        (double)PmProjectApi.Read(control, "Max"), PmProjectOptions(control));
                    if (value == null) return $"invalid {kind} value for '{setting.Name}' on '{id}'";
                    if (kind == "Asset" || kind == "AssetMulti")
                    {
                        string category = PmProjectApi.Text(control, "AssetCategory");
                        foreach (string asset in value as string[] ?? new[] { (string)value })
                        {
                            if (asset.Length == 0) continue;
                            var options = ((IEnumerable)PmProjectApi.Call(PmProjectApi.Assets(mod), "Items", category)).Cast<object>();
                            if (!options.Any(a => PmProjectApi.Text(a, "Id") == asset)) return $"unknown asset in '{category}'";
                        }
                    }
                }
            }
            if (step["children"] is JArray children)
            {
                foreach (JObject child in children)
                {
                    string error = PmDesignValidate(mod, child, preset, gen);
                    if (error != null) return error;
                }
            }
            return null;
        }

        private static string PmDesignStamp(Assembly mod, object store, bool preset, string type, string id)
        {
            if (preset)
            {
                object item = PmProjectApi.Call(store, "Find", type, id);
                if (item == null || (bool)PmProjectApi.Read(item, "IsOverride")) return null;
                return ((DateTime)PmProjectApi.Read(item, "Modified")).Ticks + "|" + PmProjectApi.Text(item, "Name") +
                    "|" + PmDesignData(mod, PmProjectApi.Read(item, "Step")).ToString(Formatting.None);
            }
            object entry = PmProjectApi.Call(store, "Find", id);
            if (entry == null || !(bool)PmProjectApi.Read(entry, "Custom")) return null;
            object recipe = PmProjectApi.Read(entry, "Recipe");
            if (PmProjectApi.Text(PmProjectApi.Read(recipe, "Root"), "Layer") != type) return null;
            return PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipeJson"), "Write", recipe, null, null).ToString();
        }

        internal static bool PmOwnsDesign(string receipt, string current) =>
            !string.IsNullOrEmpty(receipt) && string.Equals(receipt, current, StringComparison.Ordinal);

        // Persist through Placemaker's own atomic writer. Restore its in-memory
        // snapshot if saving the new preset or removing our copy fails.
        private static bool PmDesignPersist(Assembly mod, object presets, string before)
        {
            if (PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Game.Settings.PresetFile"), "Save", presets) != null) return true;
            presets.GetType().GetMethod("Load", new[] { typeof(string) }).Invoke(presets, new object[] { before });
            return false;
        }

        private BridgeResponse PmDesignCleanup(Assembly mod, object store, bool preset, string type, string id, bool dryRun)
        {
            string key = (preset ? "preset" : "recipe") + "|" + type + "|" + id;
            var receipts = PmDesignReceipts();
            if (!receipts.TryGetValue(key, out string stamp)) return BridgeResponse.Error(409, "cleanup only applies to designs saved by this game session's bridge");
            if (!preset) PmProjectApi.Call(store, "Reload");
            if (!PmOwnsDesign(stamp, PmDesignStamp(mod, store, preset, type, id)))
                return BridgeResponse.Error(409, "design changed or no longer exists. Cleanup refused");
            if (!dryRun)
            {
                if (preset)
                {
                    string before = PmProjectApi.Call(store, "Write").ToString();
                    if (!(bool)PmProjectApi.Call(store, "Delete", type, id) || !PmDesignPersist(mod, store, before))
                        return BridgeResponse.Error(500, "Placemaker could not remove the preset");
                }
                else if (!(bool)PmProjectApi.Call(store, "Delete", id))
                    return BridgeResponse.Error(500, "Placemaker could not remove the recipe");
                receipts.Remove(key);
            }
            return BridgeResponse.Json(new { dryRun, type, id, removed = !dryRun });
        }

        private BridgeResponse PlacemakerDesign(BridgeRequest request, Assembly mod)
        {
            if (request.Path == "/placemaker/design")
            {
                if (request.Method != "GET") return BridgeResponse.Error(405, "use GET to list or export");
                request.Query.TryGetValue("type", out string layer);
                request.Query.TryGetValue("id", out string key);
                request.Query.TryGetValue("kind", out string category);
                request.Query.TryGetValue("action", out string verb);
                if ((category != "preset" && category != "recipe") ||
                    (verb == "list" ? key != null : verb != "export" || string.IsNullOrWhiteSpace(key)))
                    return BridgeResponse.Error(400, "choose recipe or preset and list, or export with an ID");
                return PmDesignRead(request, mod, category == "preset", layer, key);
            }
            if (request.Path != "/build/placemaker/design" || request.Method != "POST" || request.Query.Count != 0)
                return BridgeResponse.Error(405, "design changes require POST with a JSON body only");

            string problem = PmDesignReadBody(request.Body, out var args);
            if (problem != null) return BridgeResponse.Error(400, problem);
            bool dryRun = (bool?)args["dryRun"] ?? true;
            string action = (string)args["action"], kind = (string)args["kind"], name = (string)args["name"];
            bool preset = kind == "preset";
            object recipes = PlacemakerRecipeStore(mod);
            object store = preset ? PmDesignPresets(mod) : recipes;
            if (recipes == null || store == null) return BridgeResponse.Error(409, "Placemaker library is unavailable");
            if (!dryRun && ((bool)PmProjectApi.Read(PmProjectApi.Build(mod), "Busy") || (bool)PmProjectApi.Read(PlacemakerTool(mod), "IsActive")))
                return BridgeResponse.Error(409, "finish the active Placemaker operation before changing the library");
            if (preset && (int)PmProjectApi.Read(store, "LoadedFormatVersion") != 1)
                return BridgeResponse.Error(409, "unsupported player preset file version");
            if (action == "cleanup")
                return PmDesignCleanup(mod, store, preset, (string)args["type"], (string)args["id"], dryRun);

            object recipe;
            if (action == "import")
            {
                problem = PmDesignValidate(mod, (JObject)args["data"]["root"], preset);
                if (problem != null) return BridgeResponse.Error(400, problem);
                object file = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipeJson"), "Parse", args["data"].ToString(Formatting.None));
                recipe = PmProjectApi.Read(file, "Recipe");
                PmProjectApi.Call(PmProjectApi.Read(PlacemakerTool(mod), "Editor"), "ApplyDefaults", recipe);
                object generator = PmProjectApi.Generator(mod, PmProjectApi.Text(PmProjectApi.Read(recipe, "Root"), "Layer"));
                PmProjectApi.Set(recipe, "Icon", PmProjectApi.Read(generator, "Icon"));
            }
            else
            {
                uint seed = (uint?)args["seed"] ?? 1u;
                if (args["type"] != null)
                {
                    object generator = PmProjectApi.Generator(mod, (string)args["type"]);
                    if (generator == null) return BridgeResponse.Error(404, "unknown generator");
                    recipe = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Recipe"), "Single", generator, seed);
                }
                else recipe = PmProjectApi.Call(recipes, "Instantiate", (string)args["recipe"], seed);
                if (recipe == null) return BridgeResponse.Error(404, "source recipe not found");
                if (args["seed"] != null) PmProjectApi.Set(PmProjectApi.Read(recipe, "Root"), "Seed", seed);
                if (args["preset"] != null) problem = PmApplyDesignPreset(mod, recipe, "0", (string)args["preset"]);
                if (problem == null) problem = PmProjectSettings(mod, recipe, args["settings"]?.ToString(Formatting.None), out _);
                if (problem == null && args["layers"] != null)
                {
                    var layerRequest = new BridgeRequest();
                    layerRequest.Query["layers"] = args["layers"].ToString(Formatting.None);
                    problem = PlacemakerLayers(layerRequest, mod, recipe, seed);
                }
                if (problem == null && args["edits"] is JArray edits) problem = PmDesignEdits(mod, recipe, edits);
                if (problem != null) return BridgeResponse.Error(400, problem);
            }

            object root = PmProjectApi.Read(recipe, "Root");
            string type = PmProjectApi.Text(root, "Layer");
            if (PmNeedsPlatter(root) && !CanUsePlatter(mod))
                return BridgeResponse.Error(409, PlatterRequired);
            object savedStep = preset ? PmProjectApi.Call(store, "Capture", root) : root;
            JObject data = PmDesignData(mod, savedStep);
            int count = 0;
            problem = PmDesignCheckStep((JObject)data["root"], 1, ref count) ?? PmDesignValidate(mod, (JObject)data["root"], preset);
            if (problem != null) return BridgeResponse.Error(400, problem);
            string id = null;
            if (!dryRun)
            {
                if (preset)
                {
                    string before = PmProjectApi.Call(store, "Write").ToString();
                    object created = PmProjectApi.Call(store, "SaveAs", root, name, (string)args["preset"] ?? "");
                    if (created == null || !PmDesignPersist(mod, store, before))
                        return BridgeResponse.Error(500, "Placemaker failed to save the new preset");
                    id = PmProjectApi.Text(created, "Id");
                }
                else
                {
                    uint salt = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0);
                    string expected = (string)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipeJson"), "NewPlayerRecipeId", name, salt);
                    if (PmProjectApi.Call(store, "Find", expected) != null) return BridgeResponse.Error(409, "new recipe ID already exists");
                    id = (string)PmProjectApi.Call(store, "SaveAs", recipe, name, salt);
                    if (id != expected) return BridgeResponse.Error(500, "Placemaker failed to save the new recipe");
                }
                string stamp = PmDesignStamp(mod, store, preset, type, id);
                if (stamp == null) return BridgeResponse.Error(500, "save result unknown. Check the design list before retrying");
                PmDesignReceipts()[kind + "|" + type + "|" + id] = stamp;
            }
            return BridgeResponse.Json(new
            {
                action, kind, type, name, id, dryRun, saved = !dryRun, data,
                note = preset ? "Presets retain the layer settings and enabled native features. Reuse via type and preset ID."
                    : "Recipes retain the reusable layer tree. Supply site geometry and entrances when planning."
            });
        }
    }
}
