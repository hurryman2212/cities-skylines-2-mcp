using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Placemaker v2 ParkStatsEstimator limits. The effective vanilla band
        // depends on the area and is calculated by the mod during planning.
        internal sealed class PmParkInput
        {
            internal static readonly Dictionary<string, (double min, double max, double step)> Limits =
                new Dictionary<string, (double, double, double)>(StringComparer.Ordinal)
                {
                    ["attractiveness"] = (0, 175, 1),
                    ["leisure"] = (0, 125, 1),
                    ["coverageRange"] = (250, 10000, 50),
                    ["coverageCapacity"] = (100, 20000, 50),
                    ["entertainment"] = (1, 20, 0.5),
                    ["upkeep"] = (0, 100000, 50),
                };

            private bool? m_Enabled;
            private bool? m_KeepVanilla;
            private bool m_Reset;
            private readonly Dictionary<string, double> m_Overrides = new Dictionary<string, double>();

            internal string Parse(string raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return "parkStats must be a JSON object";
                try
                {
                    var input = JObject.Parse(raw, new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                    });
                    foreach (var p in input.Properties())
                    {
                        if (p.Name == "overrides")
                        {
                            if (!(p.Value is JObject values)) return "parkStats.overrides must be an object";
                            foreach (var stat in values.Properties())
                            {
                                if (!Limits.TryGetValue(stat.Name, out var limit))
                                    return $"unknown park statistic '{stat.Name}'";
                                if (stat.Value.Type != JTokenType.Integer && stat.Value.Type != JTokenType.Float)
                                    return $"{stat.Name} requires a number";
                                double value = (double)stat.Value;
                                if (!(value >= limit.min && value <= limit.max) || (value - limit.min) % limit.step != 0)
                                    return $"{stat.Name} must be {limit.min} through {limit.max} in steps of {limit.step}";
                                m_Overrides.Add(stat.Name, value);
                            }
                            continue;
                        }
                        if (p.Value.Type != JTokenType.Boolean) return $"expected a boolean for parkStats.{p.Name}";
                        switch (p.Name)
                        {
                            case "enabled": m_Enabled = (bool)p.Value; break;
                            case "keepVanilla": m_KeepVanilla = (bool)p.Value; break;
                            case "reset": m_Reset = (bool)p.Value; break;
                            default: return $"unknown parkStats option '{p.Name}'";
                        }
                    }
                }
                catch (Exception e) when (e is JsonException || e is OverflowException || e is FormatException)
                {
                    return "parkStats must be a JSON object with unique keys and finite numbers";
                }
                return !m_Reset && !m_Enabled.HasValue && !m_KeepVanilla.HasValue && m_Overrides.Count == 0
                    ? "provide at least one park statistic or option" : null;
            }

            // Like the editor's ResetParkStat, a reset preserves the enabled
            // switch. Retain the recipe's vanilla band unless explicitly changed.
            internal void Apply(object settings)
            {
                var values = (Dictionary<string, double>)PmProjectApi.Read(settings, "Overrides");
                bool enabled = m_Enabled ?? (bool)PmProjectApi.Read(settings, "Enabled");
                if (m_Reset) values.Clear();
                settings.GetType().GetProperty("Enabled").SetValue(settings, enabled);
                if (m_Reset || m_KeepVanilla.HasValue)
                    PmProjectApi.Set(settings, "KeepVanilla", m_KeepVanilla ?? true);
                foreach (var stat in m_Overrides) values[stat.Key] = stat.Value;
            }
        }

        private string PmParkOptions(BridgeRequest request, Assembly mod, object recipe)
        {
            if (!request.Query.TryGetValue("parkStats", out string raw)) return null;
            var options = new PmParkInput();
            string problem = options.Parse(raw);
            if (problem != null) return problem;
            var input = PmProjectApi.TypeOf(mod, "Core.Build.ParkStatsInput");
            if (PmProjectApi.Call(input, "KindOf", recipe, null).ToString() == "NotApplicable")
                return "Placemaker does not offer park statistics for this recipe";
            object original = PmProjectApi.Read(recipe, "ParkStats");
            object copy = original == null
                ? Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Core.Build.ParkStatsSettings"))
                : PmProjectApi.Call(original, "Clone");
            options.Apply(copy);
            PmProjectApi.Set(recipe, "ParkStats", copy);
            return null;
        }

        private static object PmParkPreview(Assembly mod, object recipe, object plan, double area)
        {
            object settings = PmProjectApi.Read(recipe, "ParkStats");
            if (settings == null) return null;
            object input = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Build.ParkStatsInput"), "From", plan, area, recipe);
            object result = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Build.ParkStatsEstimator"), "Estimate", input, settings);
            return new
            {
                applicable = PmProjectApi.Read(result, "Applicable"), kind = PmProjectApi.Text(result, "Kind"),
                enabled = PmProjectApi.Read(result, "Enabled"), keepVanilla = PmProjectApi.Read(result, "KeepVanilla"),
                visitors = PmProjectApi.Read(result, "Visitors"),
                stats = PmProjectApi.Items(result, "Stats").Select(s => new
                {
                    id = PmProjectApi.Text(s, "Id"), value = PmProjectApi.Read(s, "Value"),
                    suggested = PmProjectApi.Read(s, "Suggested"), overridden = PmProjectApi.Read(s, "Overridden"),
                    clamped = PmProjectApi.Read(s, "Clamped"), bandMin = PmProjectApi.Read(s, "BandMin"),
                    bandMax = PmProjectApi.Read(s, "BandMax"), unit = PmProjectApi.Read(s, "Unit"),
                }).ToArray(),
                note = "Placemaker estimates. Actual effects depend on mod settings, grouping, road access and space for a park building.",
            };
        }

        private BridgeResponse PlacemakerOptions(BridgeRequest request, Assembly mod)
        {
            bool write = request.Path == "/build/placemaker/options";
            if ((!write && request.Path != "/placemaker/options") || request.Method != (write ? "POST" : "GET"))
                return BridgeResponse.Error(405, "GET /placemaker/options or POST /build/placemaker/options");
            if (request.Query.Keys.Any(k => k != "zone" && (!write || (k != "look" && k != "dryRun"))))
                return BridgeResponse.Error(400, "unsupported zone style parameter");

            var type = PmProjectApi.TypeOf(mod, "Game.Neighbours.NeighbourPolishSystem");
            var system = World.GetExistingSystemManaged(type);
            if (system == null || !system.Enabled) return BridgeResponse.Error(503, "Outgrow is unavailable");
            var api = new OutgrowApi(type, system);
            if (!api.SwitchesRead) return BridgeResponse.Error(409, "Outgrow city settings are still loading");
            string[] looks = api.Looks();
            var current = JObject.Parse((string)PmProjectApi.Call(type, "ZoneLooksJson"));
            request.Query.TryGetValue("zone", out string filter);
            var zones = new List<object>();
            foreach (var row in (IEnumerable)PmProjectApi.Call(system, "Zones"))
            {
                string zone = OutgrowApi.Field<string>(row, "Item1");
                if (filter != null && filter != zone) continue;
                if (write && filter == null) return BridgeResponse.Error(400, "provide an exact zone ID");
                string kind = OutgrowApi.Field<string>(row, "Item2");
                string defaultLook = (string)PmProjectApi.Call(type, "DefaultZoneLook", zone, kind);
                string kindLook = (string)PmProjectApi.Call(type, "ZoneTheme", kind);
                string inherited = kindLook == "off" || looks.Contains(kindLook) ? kindLook : defaultLook;
                string previous = (string)current[zone];
                if (write)
                {
                    if (!api.FeatureEnabled || api.Busy)
                        return BridgeResponse.Error(409, "Outgrow is disabled or processing other changes");
                    return PmChangeZoneStyle(request, zone, looks, previous, inherited, chosen =>
                    {
                        // This UI action updates PolishCityZoneLook in the city.
                        // Never write the global default settings or restamp lots.
                        PmProjectApi.Call(PlacemakerTool(mod), "SetPolishZoneLook", zone, chosen ?? "");
                        return (string)JObject.Parse((string)PmProjectApi.Call(type, "ZoneLooksJson"))[zone];
                    });
                }
                zones.Add(new { zone, kind, look = api.ZoneLook(zone, kind), overrideLook = previous, inherited, defaultLook });
            }
            if (write || (filter != null && zones.Count == 0))
                return BridgeResponse.Error(404, "unknown zone. Use the exact zone ID from cs2_placemaker_options");
            return BridgeResponse.Json(new
            {
                zones, availableLooks = looks, featureEnabled = api.FeatureEnabled, hidden = api.Paused,
                frozen = api.Frozen, busy = api.Busy, autoNewBuildings = api.AutoNewBuildings,
                parkStats = PmParkInput.Limits.Select(kv => new
                {
                    id = kv.Key, kv.Value.min, kv.Value.max, kv.Value.step,
                }).ToArray(),
            });
        }

        internal static BridgeResponse PmChangeZoneStyle(BridgeRequest request, string zone, string[] looks,
            string previous, string inherited, Func<string, string> setAndRead)
        {
            bool dryRun = true;
            if (request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out dryRun))
                return BridgeResponse.Error(400, "dryRun must be true or false");
            if (!request.Query.TryGetValue("look", out string look)
                || (look != "off" && look != "inherit" && !looks.Contains(look)))
                return BridgeResponse.Error(400, "choose an available look ID, off or inherit");
            // Placemaker persists zone and style IDs as FixedString128Bytes
            // and FixedString64Bytes. Reject IDs that would be truncated.
            if (string.IsNullOrWhiteSpace(zone) || zone.StartsWith("kind:", StringComparison.Ordinal)
                || Encoding.UTF8.GetByteCount(zone) > 125 || Encoding.UTF8.GetByteCount(look) > 61)
                return BridgeResponse.Error(400, "zone or look ID cannot be stored safely");
            string selected = look == "inherit" ? null : look;
            bool different = selected != previous;
            if (different && !dryRun && setAndRead(selected) != selected)
                return BridgeResponse.Error(500, "Placemaker change not verified. Inspect this zone before retrying.");
            return BridgeResponse.Json(new
            {
                zone, dryRun, previousOverride = previous, requested = look, inherited,
                resultingLook = selected ?? inherited, changed = different && !dryRun, wouldChange = different,
                note = "This city's default for one zone type. Existing lots are not stamped. Save the city to keep the change.",
            });
        }
    }
}
