using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.City;
using Game.Common;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        internal static class PmParcelCheck
        {
            // Platter 1.7 registers one placeholder per supported lot size.
            public static bool Size(string asset, out int width, out int depth)
            {
                const string prefix = "ParcelPlaceholder ";
                width = depth = 0;
                if (asset == null || asset.Length != prefix.Length + 3
                    || !asset.StartsWith(prefix, StringComparison.Ordinal) || asset[prefix.Length + 1] != 'x')
                    return false;
                width = asset[prefix.Length] - '0';
                depth = asset[prefix.Length + 2] - '0';
                return width >= 1 && width <= 8 && depth >= 2 && depth <= 6;
            }

            public static bool Matches(float3 center, float yaw, int width, int depth, float3[] corners)
            {
                if (!math.all(math.isfinite(center)) || !math.isfinite(yaw) || corners == null || corners.Length != 4)
                    return false;
                // PlatterLayer.PlanLots insets every side by half a metre. A,B
                // are the road-facing edge. Ignore differences in terrain height.
                var front = new float2(math.sin(yaw), math.cos(yaw));
                var right = new float2(front.y, -front.x);
                float w = width * 4f - 0.5f, d = depth * 4f - 0.5f;
                float direction = math.dot(corners[0].xz - center.xz, right) < 0f ? -1f : 1f;
                for (int i = 0; i < 4; i++)
                {
                    if (!math.all(math.isfinite(corners[i]))) return false;
                    float2 offset = corners[i].xz - center.xz;
                    float expected = i == 0 || i == 3 ? w * direction : -w * direction;
                    if (math.abs(math.dot(offset, right) - expected) > 0.05f
                        || math.abs(math.dot(offset, front) - (i < 2 ? d : -d)) > 0.05f) return false;
                }
                return true;
            }
        }

        // Both PlatterLayer and PolishLookLayer(usePlatter) emit one placeholder
        // and one overwrite quad per lot. Inspect the final composed plan because
        // later clipping and zone guards can remove or rewrite either list.
        private string PmPlatterPlan(Assembly mod, object recipe, object plan, out object report)
        {
            report = null;
            if (!PmNeedsPlatter(PmProjectApi.Read(recipe, "Root"))) return null;
            if (!CanUsePlatter(mod)) return PlatterRequired;
            const int limit = 64;
            var prefabs = World.GetExistingSystemManaged<PrefabSystem>();
            var city = World.GetExistingSystemManaged<CityConfigurationSystem>();
            string theme = city != null && prefabs.TryGetPrefab<ThemePrefab>(city.defaultTheme, out var current)
                ? current.assetPrefix : "";
            object catalog = PmProjectApi.Assets(mod);
            MethodInfo resolve = PmProjectApi.TypeOf(mod, "Game.IAssetCatalog").GetMethod("Resolve");
            var checkedPrefabs = new Dictionary<string, bool>();
            var zoneNames = new Dictionary<string, string>();
            var warnings = new List<string>();
            var errors = new List<string>();
            var lots = new List<object>();
            var summaries = new List<object>();
            int lotCount = 0, cellCount = 0, layerCount = 0;

            void Issue(List<string> messages, string text)
            {
                if (messages.Count < 16 && !messages.Contains(text)) messages.Add(text);
            }

            bool Usable(Entity entity) => entity != Entity.Null && EntityManager.Exists(entity)
                && !EntityManager.HasComponent<Deleted>(entity) && EntityManager.HasComponent<PrefabData>(entity)
                && EntityManager.IsComponentEnabled<PrefabData>(entity) && !IsLocked(entity);

            string ResolveZone(string name)
            {
                if (string.IsNullOrWhiteSpace(name)) return null;
                if (zoneNames.TryGetValue(name, out string known)) return known;
                var reference = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Core.AssetRef"), name, Array.Empty<string>());
                Entity entity = (Entity)resolve.Invoke(catalog, new[] { reference, "zone" });
                string actual = null;
                if (Usable(entity) && EntityManager.HasComponent<ZoneData>(entity))
                {
                    string resolved = prefabs.GetPrefabName(entity);
                    string themed = (string)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Layers.Common.ZoneKinds"),
                        "ForTheme", name, theme);
                    if (resolved == name || resolved == themed) actual = resolved;
                }
                return zoneNames[name] = actual;
            }

            foreach (object layer in PmProjectApi.Items(plan, "Layers"))
            {
                string type = PmProjectApi.Text(layer, "GeneratorId");
                string path = PmProjectApi.Text(layer, "StepPath");
                var facts = (IDictionary<string, double>)PmProjectApi.Read(layer, "Facts");
                var parcels = PmProjectApi.Items(layer, "Objects").Where(o => o != null &&
                    PmProjectApi.Text(o, "Category") == "platter.lot").ToList();
                if (type != "platter" && parcels.Count == 0 && !facts.ContainsKey("platterChains"))
                {
                    string stepPath = (string)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Touches"), "StepOf", path);
                    object step = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.RecipePaths"), "Resolve", recipe, stepPath);
                    if (step == null || !(((IDictionary)PmProjectApi.Read(PmProjectApi.Read(step, "Settings"), "Values"))["usePlatter"] is true))
                        continue;
                }
                layerCount++;
                var zones = PmProjectApi.Items(layer, "Zoning").ToList();
                var stats = new Dictionary<string, double>();
                foreach (object stat in PmProjectApi.Items(layer, "Stats"))
                {
                    string key = PmProjectApi.Text(stat, "Key");
                    if (key.StartsWith("Placemaker.Platter.Stat.", StringComparison.Ordinal))
                        stats[key] = (double)PmProjectApi.Read(stat, "Value");
                }
                foreach (object issue in PmProjectApi.Items(layer, "Issues"))
                {
                    string key = PmProjectApi.Text(issue, "Key");
                    if (key.StartsWith("Placemaker.Platter.Issue.", StringComparison.Ordinal)) Issue(warnings, key);
                }
                if (parcels.Count == 0) Issue(errors, $"{path}: no Platter lots fit; select vacant land along a completed surface road");
                if (parcels.Count != zones.Count)
                    Issue(errors, $"{path}: {parcels.Count} Platter placeholders but {zones.Count} zoning quads");
                int layerCells = 0;
                for (int i = 0; i < parcels.Count; i++)
                {
                    object obj = parcels[i];
                    object asset = PmProjectApi.Read(obj, "Asset");
                    string prefab = PmProjectApi.Text(asset, "Id");
                    if (!PmParcelCheck.Size(prefab, out int width, out int depth))
                    {
                        Issue(errors, $"{path}: invalid Platter placeholder '{prefab}'");
                        continue;
                    }
                    if (!checkedPrefabs.TryGetValue(prefab, out bool available))
                    {
                        Entity entity = (Entity)resolve.Invoke(catalog, new[] { asset, "platter.lot" });
                        available = Usable(entity) && prefabs.TryGetPrefab<PrefabBase>(entity, out var item)
                            && item.GetType().FullName == "Game.Prefabs.ParcelPlaceholderPrefab" && item.name == prefab
                            && (int)PmProjectApi.Read(item, "m_LotWidth") == width
                            && (int)PmProjectApi.Read(item, "m_LotDepth") == depth;
                        checkedPrefabs[prefab] = available;
                    }
                    if (!available) Issue(errors, $"Unavailable, locked or substituted Platter prefab: {prefab}");
                    layerCells += width * depth;
                    if (i >= zones.Count || zones[i] == null)
                    {
                        Issue(errors, $"{path}: missing zone quad at lot {i}");
                        continue;
                    }
                    object quad = zones[i];
                    float3 p = (float3)PmProjectApi.Read(obj, "Position");
                    float yaw = (float)PmProjectApi.Read(obj, "Yaw");
                    var ring = new[] { "A", "B", "C", "D" }.Select(k => (float3)PmProjectApi.Read(quad, k)).ToArray();
                    bool aligned = PmParcelCheck.Matches(p, yaw, width, depth, ring);
                    if (!aligned) Issue(errors, $"{path}: zoning quad no longer matches Platter lot {i}");
                    bool overwrite = (bool)PmProjectApi.Read(quad, "Overwrite");
                    if (!overwrite) Issue(errors, $"{path}: Platter zoning lost its overwrite flag");
                    string requestedZone = PmProjectApi.Text(quad, "ZoneId");
                    string zone = ResolveZone(requestedZone);
                    if (zone == null) Issue(errors, $"Unavailable, locked or substituted Platter zone: {requestedZone}");
                    else if (zone != requestedZone) Issue(warnings, $"City theme maps {requestedZone} to {zone}");
                    if (lots.Count < limit)
                        lots.Add(new
                        {
                            stepPath = path, index = i, prefab, center = new { x = p.x, y = p.y, z = p.z },
                            rotationDegrees = math.degrees(yaw), width, depth, cells = width * depth,
                            requestedZone, zone, overwrite, aligned, available,
                        });
                }
                if ((stats.TryGetValue("Placemaker.Platter.Stat.Lots", out double expected) && expected != parcels.Count)
                    || (stats.TryGetValue("Placemaker.Platter.Stat.Cells", out double cells) && cells != layerCells))
                    Issue(errors, $"{path}: Platter's reported lot or cell count differs from the final plan");
                lotCount += parcels.Count;
                cellCount += layerCells;
                if (summaries.Count < limit)
                    summaries.Add(new
                    {
                        type, stepPath = path, lotCount = parcels.Count, cellCount = layerCells, zoningQuads = zones.Count,
                        surfaces = ((ICollection)PmProjectApi.Read(layer, "Surfaces")).Count, stats,
                        facts = facts.Where(p => p.Key.StartsWith("platter", StringComparison.Ordinal))
                            .ToDictionary(p => p.Key, p => p.Value),
                    });
            }
            if (lotCount == 0) Issue(errors, "Placemaker did not produce any Platter lots");
            report = new
            {
                valid = errors.Count == 0, lotCount, cellCount, layerCount, layers = summaries, lots,
                limit, returned = lots.Count, truncated = lots.Count < lotCount || layerCount > summaries.Count,
                errors, warnings,
                note = "Preview only. Each parcel overwrites zoning within its inset quad. Verify the resulting parcels, zones and road connections after the job finishes.",
            };
            return errors.FirstOrDefault();
        }
    }
}
