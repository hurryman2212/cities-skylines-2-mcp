using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Prefabs;
using Unity.Entities;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private bool m_GeneratedBuildingsPending;

        private bool? PmGeneratorAvailable(Assembly mod)
        {
            var type = mod.GetType("Placemaker.Game.Buildings.DevelopmentPrefabSystem");
            var service = type == null ? null : World.GetExistingSystemManaged(type);
            object host = service == null ? null : type.GetProperty("Host")?.GetValue(service);
            if (host != null) return host.GetType().GetProperty("Available")?.GetValue(host) as bool?;
            Type node = mod.GetType("Placemaker.Game.Buildings.NodeGeneratorHost");
            var find = node?.GetMethod("FindNode", BindingFlags.NonPublic | BindingFlags.Static);
            return find == null ? (bool?)null : !string.IsNullOrEmpty((string)find.Invoke(null, null));
        }

        // The game binds the ID only when loading, so refreshing the in-memory
        // lookup is best effort. It must never block the player's save.
        private void PmBeforeSave()
        {
            if (!m_GeneratedBuildingsPending) return;
            try
            {
                Assembly mod = ActivePlacemaker();
                if (mod == null) return;
                var request = new BridgeRequest { Method = "POST" };
                request.Query.Add("dryRun", "false");
                if (PmSyncBuildings(request, mod).Status != 200)
                    Mod.Log.Warn("Placemaker IDs still pending. Run cs2_placemaker_sync_buildings before reload.");
            }
            catch (Exception e)
            {
                Mod.Log.Warn("Placemaker prefab lookup could not be refreshed: " + e.GetBaseException().Message);
            }
        }

        // A freshly generated building is registered before its asset gets a
        // GUID. Serialization uses the final GUID but 1.7's lookup still has
        // only the initial name. Do not remove or re-register live prefabs.
        internal static bool PmGeneratedId(string name, string guid, string id)
        {
            return name != null && name.Length == 13 && name.StartsWith("PMDev", StringComparison.Ordinal)
                && name.Skip(5).All(Uri.IsHexDigit) && guid != null && guid.Length == 32
                && guid.All(Uri.IsHexDigit) && guid.Any(c => c != '0')
                && string.Equals(id, "BuildingPrefab/" + name + "/" + guid, StringComparison.OrdinalIgnoreCase);
        }

        private BridgeResponse PmSyncBuildings(BridgeRequest request, Assembly mod)
        {
            bool dryRun = true;
            if (request.Method != "POST" || request.Query.Keys.Any(key => key != "dryRun")
                || (request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out dryRun)))
                return BridgeResponse.Error(400, "use POST with optional boolean dryRun");
            if ((bool)PmProjectApi.Read(PmProjectApi.Build(mod), "Busy"))
                return BridgeResponse.Error(409, "wait for Placemaker construction before updating the prefab index");
            var system = World.GetExistingSystemManaged<PrefabSystem>();
            var buildingSystem = World.GetExistingSystemManaged(PmProjectApi.TypeOf(mod, "Game.Buildings.DevelopmentPrefabSystem"));
            if (buildingSystem == null || system == null)
                return BridgeResponse.Error(409, "generated building system is unavailable");
            var store = PmProjectApi.Read(buildingSystem, "Store");
            if (store == null || !(typeof(PrefabSystem).GetField("m_PrefabIndices",
                BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(system) is Dictionary<PrefabID, int> index))
                return BridgeResponse.Error(503, "unsupported building registry");
            var candidates = new List<(PrefabID saved, int index)>();
            int present = 0;
            var skipped = new List<string>();
            foreach (var pair in index)
            {
                string name = pair.Key.GetName();
                if (name == null || !name.StartsWith("PMDev", StringComparison.Ordinal) ||
                    !pair.Key.Equals(new PrefabID("BuildingPrefab", name))) continue;
                if (!system.TryGetPrefab(pair.Key, out PrefabBase prefab) || !(prefab is BuildingPrefab)
                    || prefab.name != name || !system.TryGetEntity(prefab, out Entity entity)
                    || !EntityManager.HasComponent<PrefabData>(entity)
                    || EntityManager.GetComponentData<PrefabData>(entity).m_Index != pair.Value)
                {
                    skipped.Add(name);
                    continue;
                }
                var saved = prefab.GetPrefabID();
                var entry = PmProjectApi.Call(store, "ByPrefab", name);
                if (entry == null || !PmGeneratedId(name, PmProjectApi.Text(entry, "Guid"), saved.ToUrlSegment()))
                {
                    skipped.Add(name);
                    continue;
                }
                if (index.TryGetValue(saved, out int other))
                {
                    if (other == pair.Value) present++;
                    else skipped.Add(name);
                    continue;
                }
                candidates.Add((saved, pair.Value));
            }
            if (!dryRun)
            {
                foreach (var entry in candidates) index.Add(entry.saved, entry.index);
                if (skipped.Count == 0) m_GeneratedBuildingsPending = false;
            }
            return BridgeResponse.Json(new
            {
                dryRun, present, pending = candidates.Count, added = dryRun ? 0 : candidates.Count,
                skipped = skipped.Count, skippedNames = skipped.Take(20).ToArray(),
                note = "Refresh saved IDs before reloading in this game process. Already missing assets require reopening the original save."
            });
        }
    }
}
