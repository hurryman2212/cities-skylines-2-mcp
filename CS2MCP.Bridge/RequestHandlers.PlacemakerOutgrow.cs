using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Only the mod's public per-lot controls have safe bounds. Its internal
        // defaults also include implementation flags and composite style values.
        internal sealed class OutgrowControl
        {
            public string id, group, kind, unit;
            public double min, max, step;
            public double[] options;

            internal bool Accepts(double value)
            {
                if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > float.MaxValue) return false;
                return kind switch
                {
                    "toggle" => value == 0 || value == 1,
                    "choice" => options.Contains(value),
                    "slider" => value >= min && value <= max,
                    _ => false,
                };
            }

            internal static Dictionary<string, OutgrowControl> Discover(IEnumerable knobs)
            {
                var controls = new Dictionary<string, OutgrowControl>(StringComparer.Ordinal);
                foreach (object knob in knobs)
                {
                    if (controls.Count >= 128) throw new InvalidOperationException("too many Outgrow controls");
                    var control = new OutgrowControl
                    {
                        id = OutgrowApi.Field<string>(knob, "Id"),
                        group = OutgrowApi.Field<string>(knob, "Group"),
                        kind = OutgrowApi.Field<object>(knob, "Kind").ToString().ToLowerInvariant(),
                        unit = OutgrowApi.Field<string>(knob, "Unit"),
                        min = OutgrowApi.Field<double>(knob, "Min"),
                        max = OutgrowApi.Field<double>(knob, "Max"),
                        step = OutgrowApi.Field<double>(knob, "Step"),
                        options = Array.Empty<double>(),
                    };
                    if (control.kind == "choice")
                    {
                        // Choice ranges in v2 are placeholders (0..1 even for fill 1..3).
                        var options = OutgrowApi.Field<string[]>(knob, "Options");
                        if (options.Length == 0 || options.Length > 64) continue;
                        var parsed = new double[options.Length];
                        int n = 0;
                        foreach (string option in options)
                            if (double.TryParse(option, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                                && Math.Abs(number) <= float.MaxValue) parsed[n++] = number;
                        if (n != options.Length) continue;
                        control.options = parsed;
                        control.min = parsed.Min();
                        control.max = parsed.Max();
                    }
                    else if (control.kind != "slider" && control.kind != "toggle") continue;
                    controls.Add(control.id, control);
                }
                return controls;
            }
        }

        internal sealed class OutgrowCommand
        {
            public const int Limit = 64;
            public readonly List<Entity> Lots = new List<Entity>();
            public float2[] Outline;
            public string Action;
            public string Look;
            public Dictionary<string, float> Changes;
            public bool DryRun = true;
            public bool AutoSwitch => Action == "autoOn" || Action == "autoOff";
            public bool CitySwitch => AutoSwitch || Action == "enable" || Action == "disable";
            public bool IncludeControls;

            public string Parse(BridgeRequest request, IReadOnlyDictionary<string, OutgrowControl> controls)
            {
                bool write = request.Path == "/build/placemaker/outgrow";
                if (request.Query.ContainsKey("controls") && (write || !request.TryGetBool("controls", out IncludeControls)))
                    return "controls is a boolean status option";
                if (write)
                {
                    if (!request.Query.TryGetValue("action", out Action)
                        || (!CitySwitch && Action != "apply" && Action != "remove"))
                        return "action must be apply, remove, enable, disable, autoOn or autoOff";
                    if (request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out DryRun))
                        return "dryRun must be true or false";
                }
                else if (request.Query.ContainsKey("action") || request.Query.ContainsKey("dryRun"))
                    return "status requests do not accept actions or dryRun";

                if (request.Query.TryGetValue("points", out string points))
                {
                    if (write || request.Query.ContainsKey("lots")) return "points are for inspection only; select lots or points";
                    string error = SurfacePolygon.Parse(points, 0.01f, out var polygon);
                    if (error != null) return error;
                    Outline = polygon.Select(p => new float2(p.X, p.Z)).ToArray();
                }
                if (request.Query.TryGetValue("lots", out string ids))
                {
                    if (CitySwitch) return "city switches do not accept lots";
                    string[] parts = ids.Split(',');
                    if (parts.Length > Limit) return $"select at most {Limit} lots";
                    foreach (string part in parts)
                    {
                        if (!TryParseEntityRef(part, out Entity id) || id.Index <= 0 || id.Version <= 0 || Lots.Contains(id))
                            return "lots must be unique positive index:version pairs separated by commas";
                        Lots.Add(id);
                    }
                }
                if (write && !CitySwitch && Lots.Count == 0) return "explicit lot IDs are required";
                if (Action != "apply")
                    return request.Query.ContainsKey("look") || request.Query.ContainsKey("changes")
                        ? "only apply accepts look and changes" : null;

                Look = request.Query.TryGetValue("look", out string look) ? look : "zone";
                if (string.IsNullOrWhiteSpace(Look) || Look == "off") return "choose a look from availableLooks or zone";
                if (!request.Query.TryGetValue("changes", out string raw)) return null;
                if (raw.Length > 4096) return "changes must be a small JSON object";
                try
                {
                    JObject values = JObject.Parse(raw, new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                    });
                    Changes = new Dictionary<string, float>();
                    foreach (var item in values)
                    {
                        if (item.Value.Type != JTokenType.Float && item.Value.Type != JTokenType.Integer)
                            return $"expected a numeric value for '{item.Key}'";
                        double value = (double)item.Value;
                        if (controls == null || !controls.TryGetValue(item.Key, out var control) || !control.Accepts(value))
                            return $"unknown or out-of-range Outgrow setting '{item.Key}'";
                        Changes.Add(item.Key, (float)value);
                    }
                }
                catch (Exception ex) when (ex is JsonException || ex is OverflowException || ex is FormatException)
                {
                    return "changes must be a JSON object with unique numeric settings";
                }
                return null;
            }
        }

        // Bind only the public Placemaker v2 operations used by the painter.
        // No mod reference is required when the bridge is built or loaded.
        private sealed class OutgrowApi
        {
            public readonly Type Type;
            public readonly ComponentSystemBase System;
            public OutgrowApi(Type type, ComponentSystemBase system)
            {
                Type = type;
                System = system;
            }

            public bool FeatureEnabled => (bool)Type.GetField("FeatureEnabled").GetValue(null);
            public bool AutoNewBuildings => (bool)Type.GetField("PolishNew").GetValue(null);
            public bool AutoLevelUps => (bool)Type.GetField("PolishLevelUps").GetValue(null);
            public bool AutoGameChanges => (bool)Type.GetField("PolishGameChanges").GetValue(null);
            public bool AutoGameRemovals => (bool)Type.GetField("PolishGameRemovals").GetValue(null);
            public bool SwitchesRead => (bool)Type.GetProperty("SwitchesRead").GetValue(null);
            public bool Paused => (bool)Type.GetProperty("Paused").GetValue(null);
            public bool Frozen => (bool)Type.GetProperty("Frozen").GetValue(null);
            public bool Busy => (bool)Type.GetProperty("Busy").GetValue(null);
            public int Waiting => (int)Type.GetProperty("Waiting").GetValue(null);

            public static T Field<T>(object instance, string name) =>
                (T)instance.GetType().GetField(name).GetValue(instance);

            public string[] Looks() => ((IEnumerable)Type.GetProperty("Looks").GetValue(null))
                .Cast<object>().Select(look => Field<string>(look, "Id")).ToArray();

            public List<Entity> LotsInside(float2[] polygon) =>
                (List<Entity>)Type.GetMethod("LotsInside", new[] { typeof(IReadOnlyList<float2>) })
                    .Invoke(System, new object[] { polygon });

            public object Audit(Entity lot) =>
                Type.GetMethod("AuditOf", new[] { typeof(Entity) }).Invoke(System, new object[] { lot });

            public string Zone(Entity lot) =>
                (string)Type.GetMethod("ZoneOfLot", new[] { typeof(Entity) }).Invoke(System, new object[] { lot });

            public string ZoneLook(string zone, string kind) =>
                (string)Type.GetMethod("ZoneLook", new[] { typeof(string), typeof(string) }).Invoke(null, new object[] { zone, kind });

            public void SetRunning(bool on) =>
                Type.GetMethod("SetRunning", new[] { typeof(bool) }).Invoke(null, new object[] { on });

            public void SetNewBuildings(bool on) =>
                Type.GetMethod("SetNewBuildings", new[] { typeof(bool) }).Invoke(null, new object[] { on });

            public void Stamp(List<Entity> lots, OutgrowCommand command)
            {
                // The byte theme overload cannot select custom looks and overrides.
                var stamp = Type.GetMethod("Stamp", new[]
                {
                    typeof(IEnumerable<Entity>), typeof(bool), typeof(string), typeof(IReadOnlyDictionary<string, float>),
                });
                stamp.Invoke(null, new object[] { lots, command.Action == "apply", command.Look ?? "zone", command.Changes });
            }
        }

        private BridgeResponse PlacemakerOutgrow(BridgeRequest request, Assembly mod)
        {
            bool write = request.Path == "/build/placemaker/outgrow";
            if ((!write && request.Path != "/placemaker/outgrow") || request.Method != (write ? "POST" : "GET"))
                return BridgeResponse.Error(405, "GET /placemaker/outgrow or POST /build/placemaker/outgrow");
            var command = new OutgrowCommand();
            Type type = mod?.GetType("Placemaker.Game.Neighbours.NeighbourPolishSystem");
            if (type == null || !typeof(ComponentSystemBase).IsAssignableFrom(type))
                return BridgeResponse.Error(503, "Placemaker v2 Outgrow system is unavailable");
            var system = World.GetExistingSystemManaged(type);
            if (system == null || !system.Enabled)
                return BridgeResponse.Error(503, "Placemaker Outgrow system is inactive");

            var api = new OutgrowApi(type, system);
            try
            {
                Dictionary<string, OutgrowControl> controls = null;
                if (request.Query.ContainsKey("controls") || request.Query.ContainsKey("changes"))
                {
                    Type looks = mod.GetType("Placemaker.Core.Neighbours.PolishLooks", true);
                    controls = OutgrowControl.Discover((IEnumerable)looks.GetField("Knobs").GetValue(null));
                }
                string error = command.Parse(request, controls);
                if (error != null) return BridgeResponse.Error(400, error);
                return RunOutgrow(api, command, controls);
            }
            catch (TargetInvocationException ex)
            {
                Mod.Log.Warn($"Placemaker Outgrow failed: {ex.InnerException?.Message ?? ex.Message}");
                return BridgeResponse.Error(500, "Outgrow call failed; inspect selected lots before retrying");
            }
            catch (Exception ex) when (ex is MissingMemberException || ex is NullReferenceException || ex is InvalidCastException)
            {
                Mod.Log.Warn($"Placemaker Outgrow API unavailable: {ex.Message}");
                return BridgeResponse.Error(503, "incompatible Placemaker Outgrow API");
            }
        }

        private BridgeResponse RunOutgrow(OutgrowApi api, OutgrowCommand command, Dictionary<string, OutgrowControl> controls)
        {
            bool write = command.Action != null;
            var looks = api.Looks();
            bool enabled = api.FeatureEnabled;
            bool ready = api.SwitchesRead;
            bool paused = api.Paused;
            var reasons = new List<string>();
            if (write)
            {
                if (!ready || !enabled) reasons.Add("Placemaker is disabled or still loading the city settings");
                if (paused && !command.CitySwitch) reasons.Add("Outgrow is hidden in this city; enable it explicitly first");
                if (command.Action == "apply" && command.Look != "zone" && !looks.Contains(command.Look))
                    return BridgeResponse.Error(400, "unknown look; choose an ID from availableLooks");
            }
            var selection = command.Outline == null ? command.Lots : api.LotsInside(command.Outline);
            var lots = new List<object>();
            var targets = new List<Entity>();
            foreach (Entity lot in selection.Take(OutgrowCommand.Limit))
            {
                var id = new { index = lot.Index, version = lot.Version };
                if (!IsOutgrowLot(lot))
                {
                    if (write) reasons.Add($"{lot.Index}:{lot.Version} is not a live growable building");
                    lots.Add(new { id, eligible = false, reason = "missing, stale or not a growable building" });
                    continue;
                }
                object audit = api.Audit(lot);
                string kind = OutgrowApi.Field<string>(audit, "Kind");
                string zone = api.Zone(lot);
                string zoneLook = api.ZoneLook(zone, kind);
                bool yes = OutgrowApi.Field<bool>(audit, "Yes");
                bool constructing = OutgrowApi.Field<bool>(audit, "Building");
                bool eligible = !constructing && !EntityManager.HasComponent<Condemned>(lot);
                // Stamp(..., true, "zone", ...) unpolishes if that zone is Off.
                // The mod otherwise silently falls back to another look on unknown IDs.
                if (write && !eligible)
                    reasons.Add($"{lot.Index}:{lot.Version} is under construction or condemned");
                else if (command.Action == "apply" && command.Look == "zone" && !looks.Contains(zoneLook))
                    reasons.Add($"{lot.Index}:{lot.Version} has no active zone look; choose a specific look");
                else if (command.Action == "apply" || (command.Action == "remove" && yes))
                    targets.Add(lot);

                var at = EntityManager.GetComponentData<Game.Objects.Transform>(lot).m_Position;
                lots.Add(new
                {
                    id, eligible, prefab = PrefabNameOf(lot), x = at.x, z = at.z, kind, zone, zoneLook,
                    yes, constructing, look = OutgrowApi.Field<string>(audit, "Look"),
                    planned = OutgrowApi.Field<bool>(audit, "Planned"),
                    lotM2 = OutgrowApi.Field<float>(audit, "LotM2"),
                    gardenM2 = OutgrowApi.Field<float>(audit, "GardenM2"),
                    areas = OutgrowApi.Field<int>(audit, "Areas"),
                    paved = OutgrowApi.Field<int>(audit, "Paved"),
                    objects = OutgrowApi.Field<int>(audit, "Objects"),
                    linesMoved = OutgrowApi.Field<int>(audit, "LinesMoved"),
                    lawnsChanged = OutgrowApi.Field<int>(audit, "LawnsChanged"),
                });
            }
            if (write && !command.DryRun && reasons.Count != 0)
                return BridgeResponse.Error(409, string.Join("; ", reasons));

            bool switchNeeded = command.AutoSwitch ? (command.Action == "autoOn") != api.AutoNewBuildings
                : command.CitySwitch && (command.Action == "enable") == paused;
            bool queued = false;
            if (write && !command.DryRun)
            {
                if (switchNeeded && command.AutoSwitch) api.SetNewBuildings(command.Action == "autoOn");
                else if (switchNeeded) api.SetRunning(command.Action == "enable");
                else if (targets.Count > 0)
                {
                    api.Stamp(targets, command);
                    queued = true;
                }
            }
            return BridgeResponse.Json(new
            {
                action = command.Action ?? "status",
                dryRun = write && command.DryRun,
                valid = reasons.Count == 0, reasons, queued,
                switchChanged = switchNeeded && !command.DryRun,
                featureEnabled = enabled, switchesRead = ready, paused = api.Paused, frozen = api.Frozen,
                autoNewBuildings = api.AutoNewBuildings, autoLevelUps = api.AutoLevelUps,
                autoGameChanges = api.AutoGameChanges, autoGameRemovals = api.AutoGameRemovals,
                controls = command.IncludeControls ? controls.Values : null,
                busy = api.Busy, waiting = api.Waiting, availableLooks = looks,
                look = command.Look, changes = command.Changes,
                matched = selection.Count, returned = lots.Count, truncated = selection.Count > lots.Count,
                targetCount = targets.Count, lots,
                note = command.AutoSwitch ? "Only automatic Outgrow on new buildings is affected. Visibility and freeze settings stay unchanged."
                    : command.CitySwitch
                    ? "This city-wide visibility switch replans or hides all marked lots. Automatic growth settings are unchanged."
                    : queued ? "Placemaker queued the selected lots. The listed state precedes the edit. Query these IDs again after processing."
                    : command.Outline != null ? "Placemaker includes lots touching the outline. Apply only by explicit lot IDs."
                    : "Stamping replaces lot look overrides. Removing restores the game's original appearance.",
            });
        }

        private bool IsOutgrowLot(Entity lot)
        {
            if (!EntityManager.Exists(lot) || !EntityManager.HasComponent<Building>(lot)
                || !EntityManager.HasComponent<Game.Objects.Transform>(lot) || !EntityManager.HasComponent<PrefabRef>(lot)
                || EntityManager.HasComponent<Deleted>(lot) || EntityManager.HasComponent<Destroyed>(lot)
                || EntityManager.HasComponent<Temp>(lot)) return false;
            Entity prefab = EntityManager.GetComponentData<PrefabRef>(lot).m_Prefab;
            return EntityManager.HasComponent<BuildingData>(prefab) && EntityManager.HasComponent<SpawnableBuildingData>(prefab);
        }
    }
}
