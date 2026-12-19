using System;
using System.Reflection;
using Game.Modding;
using Game.SceneFlow;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Mono keeps assemblies after mod disposal. Resolve the active instance
        // on every request, including mutations from a stale MCP tool list.
        private Assembly ActivePlacemaker()
        {
            ModManager mods = GameManager.instance.modManager;
            if (mods == null || !mods.isInitialized || !World.IsCreated) return null;
            foreach (ModManager.ModInfo mod in mods)
            {
                if (mod.state != ModManager.ModInfo.State.Loaded || !mod.isLoaded || !mod.isValid)
                    continue;
                foreach (IMod instance in mod.instances)
                {
                    Type type = instance?.GetType();
                    if (type?.FullName != "Placemaker.Mod") continue;
                    Assembly assembly = type.Assembly;
                    Type tool = assembly.GetType("Placemaker.Game.Tool.PlacemakerToolSystem");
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
            }
            return null;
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

        private BridgeResponse HandlePlacemaker(BridgeRequest request)
        {
            bool status = request.Path == "/placemaker/status";
            try
            {
                Assembly mod = TryGetCity(out _, out _) ? ActivePlacemaker() : null;
                if (status)
                    return BridgeResponse.Json(new { active = mod != null, version = mod?.GetName().Version?.ToString() });
                if (mod == null)
                    return BridgeResponse.Error(409, "Placemaker is inactive or not ready in this city");
                switch (request.Path)
                {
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
