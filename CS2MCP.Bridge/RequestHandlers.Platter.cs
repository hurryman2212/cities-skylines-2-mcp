using System;
using System.Collections;
using System.Reflection;
using Unity.Entities;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private const string PlatterRequired = "Platter is not active or its lot prefabs are not ready in this city";

        internal static bool PlatterInstance(object instance)
        {
            var type = instance?.GetType();
            return type?.FullName == "Platter.PlatterMod"
                && ReferenceEquals(instance, type.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null));
        }

        private Assembly ActivePlatter()
        {
            try
            {
                object instance = ActiveMod("Platter.PlatterMod");
                if (!PlatterInstance(instance)) return null;
                Assembly mod = instance.GetType().Assembly;
                ComponentSystemBase Existing(string name)
                {
                    Type type = mod.GetType("Platter.Systems." + name);
                    return type == null ? null : World.GetExistingSystemManaged(type);
                }
                var search = Existing("P_ParcelSearchSystem");
                var cache = Existing("P_ZoneCacheSystem");
                var prefabs = Existing("P_PrefabsCreateSystem");
                if (search?.GetType().GetProperty("Loaded")?.GetValue(search) is true
                    && cache?.GetType().GetProperty("ZoneUIData")?.GetValue(cache) is IDictionary zones && zones.Count > 0
                    && prefabs?.GetType().GetProperty("SelectorPrefab")?.GetValue(prefabs) != null
                    && Existing("P_ParcelUpdateSystem")?.Enabled == true)
                    return mod;
            }
            catch (Exception)
            {
                // An incompatible or unloading optional mod must not disable Placemaker.
                return null;
            }
            return null;
        }

        internal static bool PlatterLotsReady(Assembly placemaker, Assembly platter) =>
            platter != null && placemaker?.GetType("Placemaker.Core.Layers.Types.Platter.PlatterLots")
                ?.GetField("Installed", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is true;

        private bool CanUsePlatter(Assembly mod) => PlatterLotsReady(mod, ActivePlatter());

        private BridgeResponse HandlePlatter(BridgeRequest request)
        {
            if (!TryGetCity(out _, out var error)) return error;
            Assembly platter = ActivePlatter();
            if (platter == null) return BridgeResponse.Error(409, PlatterRequired);
            switch (request.Path)
            {
                case "/platter/bindings":
                case "/build/platter/bindings": return ModBindings(request, platter);
                case "/platter/controls":
                case "/build/platter/controls": return PlatterControls(request, platter);
                case "/platter/parcels": return PlatterParcels(request, platter);
                case "/build/platter/edit": return PlatterEdit(request, platter);
                case "/platter/sizes":
                case "/build/platter/place": return PlatterPlacement(request, platter);
                default: return BridgeResponse.Error(404, "unknown Platter operation");
            }
        }

        internal static bool PlatterControl(string id) =>
            id == "usePlatter" || id.StartsWith("platter", StringComparison.Ordinal);

        // A saved design can enable Platter through a child or a region override.
        // In its absence the native zoning planner otherwise paints ordinary cells.
        internal static bool PmNeedsPlatter(object step)
        {
            if (step == null || PmProjectApi.Read(step, "Enabled") is false) return false;
            if (PmProjectApi.Text(step, "Layer") == "platter") return true;
            var values = (IDictionary)PmProjectApi.Read(PmProjectApi.Read(step, "Settings"), "Values");
            if (values["usePlatter"] is true) return true;
            foreach (var child in PmProjectApi.Items(step, "Children"))
                if (PmNeedsPlatter(child)) return true;
            var regions = (IDictionary)PmProjectApi.Read(step, "RegionOverrides");
            foreach (var child in regions.Values)
                if (PmNeedsPlatter(child)) return true;
            return false;
        }
    }
}
