using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Game.Modding;
using Game.SceneFlow;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Mono keeps assemblies after mod disposal. Resolve the active instance
        // on every request, including mutations from a stale MCP tool list.
        private IMod ActiveMod(string fullName)
        {
            ModManager mods = GameManager.instance.modManager;
            if (mods == null || !mods.isInitialized || !World.IsCreated) return null;
            foreach (ModManager.ModInfo mod in mods)
            {
                if (mod.state != ModManager.ModInfo.State.Loaded || !mod.isLoaded || !mod.isValid)
                    continue;
                foreach (IMod instance in mod.instances)
                    if (instance?.GetType().FullName == fullName) return instance;
            }
            return null;
        }

        private Assembly ActivePlacemaker()
        {
            Assembly assembly = ActiveMod("Placemaker.Mod")?.GetType().Assembly;
            Type tool = assembly?.GetType("Placemaker.Game.Tool.PlacemakerToolSystem");
            if (!PlacemakerReady(assembly) || tool == null || World.GetExistingSystemManaged(tool) == null)
                return null;
            Type services = assembly.GetType("Placemaker.Game.Services");
            foreach (string name in new[] { "Build", "Groups", "Assets" })
            {
                object service = services.GetField(name).GetValue(null);
                if (service == null || World.GetExistingSystemManaged(service.GetType()) != service)
                    return null;
            }
            return assembly;
        }

        internal static bool PlacemakerReady(Assembly mod)
        {
            Type services = mod?.GetType("Placemaker.Game.Services");
            object assets = services?.GetField("Assets")?.GetValue(null);
            return assets != null
                && services.GetField("Build")?.GetValue(null) != null
                && services.GetField("Groups")?.GetValue(null) != null
                && mod.GetType("Placemaker.Game.Tool.ToolRegistration")?.GetProperty("Settings")?.GetValue(null) != null
                && mod.GetType("Placemaker.Game.IAssetCatalog")?.GetProperty("Ready")?.GetValue(assets) is true;
        }

        // Large tool calls carry the entire query as a flat string map. Do
        // not merge transports, coerce JSON values, or default a missing mode.
        internal static string PmReadPayload(BridgeRequest request)
        {
            if (request.Path != "/build/placemaker/project" && request.Path != "/build/placemaker/group"
                && request.Path != "/build/placemaker/studio" && request.Path != "/build/placemaker/outgrow")
                return null;
            if (request.Method != "POST") return "Placemaker changes require POST";
            if (string.IsNullOrEmpty(request.Body))
                return request.Query.Count == 0 ? "missing Placemaker arguments" : null;
            if (request.Query.Count != 0) return "use either query parameters or a JSON body";
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var reader = new JsonTextReader(new StringReader(request.Body))
                    { DateParseHandling = DateParseHandling.None, MaxDepth = 2 };
                var payload = JObject.Load(reader, new JsonLoadSettings
                    { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) return "unexpected trailing payload";
                foreach (var p in payload.Properties())
                {
                    if (p.Value.Type != JTokenType.String || fields.ContainsKey(p.Name) || string.IsNullOrWhiteSpace(p.Name))
                        return "expected unique string-valued Placemaker arguments";
                    fields.Add(p.Name, (string)p.Value);
                }
            }
            catch (JsonException) { return "invalid Placemaker argument payload"; }
            if (fields.Count < 2 || !fields.TryGetValue("dryRun", out string mode) || (mode != "true" && mode != "false"))
                return "missing arguments or invalid dryRun in Placemaker payload";
            request.Query = fields;
            return null;
        }

        private BridgeResponse HandlePlacemaker(BridgeRequest request)
        {
            bool status = request.Path == "/placemaker/status";
            try
            {
                bool inCity = TryGetCity(out _, out _);
                Assembly mod = inCity ? ActivePlacemaker() : null;
                if (status)
                {
                    ExpireStudioImages(mod != null);
                    Assembly platter = inCity ? ActivePlatter() : null;
                    return BridgeResponse.Json(new
                    {
                        active = mod != null, version = mod?.GetName().Version?.ToString(),
                        platter = platter != null, platterVersion = platter?.GetName().Version?.ToString(),
                        platterLots = PlatterLotsReady(mod, platter),
                    });
                }
                if (mod == null)
                    return BridgeResponse.Error(409, "Placemaker is inactive or not ready in this city");
                string problem = PmReadPayload(request);
                if (problem != null) return BridgeResponse.Error(400, problem);
                switch (request.Path)
                {
                    case "/placemaker/bindings":
                    case "/build/placemaker/bindings": return ModBindings(request, mod);
                    case "/placemaker/studio-panel":
                    case "/build/placemaker/studio-panel": return PlacemakerStudioPanel(request, mod);
                    case "/placemaker/editor":
                    case "/build/placemaker/editor": return PlacemakerEditor(request, mod);
                    case "/placemaker/polish":
                    case "/build/placemaker/polish": return PlacemakerPolish(request, mod);
                    case "/placemaker/settings":
                    case "/build/placemaker/settings": return PlacemakerSettings(request, mod);
                    case "/placemaker/images": return PmListImages(request, mod);
                    case "/build/placemaker/image": return PmImportImage(request, mod);
                    case "/build/placemaker/studio/picture": return PmFinishStamp(request, mod);
                    case "/build/placemaker/sync": return PmSyncBuildings(request, mod);
                    case "/placemaker/design":
                    case "/build/placemaker/design": return PlacemakerDesign(request, mod);
                    case "/placemaker/material":
                    case "/build/placemaker/material": return PlacemakerMaterial(request, mod);
                    case "/placemaker/options":
                    case "/build/placemaker/options": return PlacemakerOptions(request, mod);
                    case "/placemaker/palettes":
                    case "/build/placemaker/palette": return PlacemakerPalette(request, mod);
                    case "/placemaker/studio":
                    case "/build/placemaker/studio": return PlacemakerStudio(request, mod);
                    case "/placemaker/groups":
                    case "/placemaker/job":
                    case "/build/placemaker/group": return PlacemakerGroups(request, mod);
                    case "/placemaker/types":
                    case "/build/placemaker/project": return PlacemakerBuild(request, mod);
                    case "/placemaker/assets": return PlacemakerAssets(request, mod);
                    case "/placemaker/recipes": return PlacemakerRecipes(request, mod);
                    case "/placemaker/outgrow":
                    case "/build/placemaker/outgrow": return PlacemakerOutgrow(request, mod);
                    default: return BridgeResponse.Error(404, "unknown Placemaker operation");
                }
            }
            catch (Exception error)
            {
                if (status) return BridgeResponse.Json(new { active = false });
                Mod.Log.Warn($"Placemaker request {request.Path} failed: {error.GetBaseException().Message}");
                return BridgeResponse.Error(500, "Placemaker operation failed. Check the mod log and current state before retrying.");
            }
        }
    }
}
