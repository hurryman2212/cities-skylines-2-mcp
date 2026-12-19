using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Game.Common;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Only bind the v2 registry API. No method, type or field name comes from HTTP.
        private static T PmGroupField<T>(object source, string field) =>
            (T)(source.GetType().GetField(field) ?? throw new MissingFieldException(field)).GetValue(source);

        private static T PmGroupProperty<T>(object source, string property) =>
            (T)(source.GetType().GetProperty(property) ?? throw new MissingMemberException(property)).GetValue(source);

        private static MethodInfo PmGroupMethod(object service, string method, params Type[] args) =>
            service.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.ExactBinding,
                null, args, null) ?? throw new MissingMethodException(method);

        private static T PmGroupCall<T>(object service, string method, int group) =>
            (T)PmGroupMethod(service, method, typeof(int)).Invoke(service, new object[] { group });

        private static string PmGroupId(Entity e) => $"{e.Index}:{e.Version}";
        private static object PmGroupPoint(float3 p) => new { x = p.x, y = p.y, z = p.z };

        private BridgeResponse PlacemakerGroups(BridgeRequest request, Assembly mod)
        {
            try
            {
                Type services = mod.GetType("Placemaker.Game.Services", true);
                object build = services.GetField("Build")?.GetValue(null);
                object registry = services.GetField("Groups")?.GetValue(null);
                if (request.Path == "/placemaker/job") return PmGroupJob(build);
                if (request.Path == "/placemaker/groups") return PmGroupList(request, registry, build);
                if (request.Path != "/build/placemaker/group") return BridgeResponse.Error(404, "unknown group operation");
                if (request.Method != "POST") return BridgeResponse.Error(405, "group changes require POST");
                if (!request.TryGetInt("group", out int group) || group <= 0)
                    return BridgeResponse.Error(400, "provide a positive group ID");
                object info = PmGroupCall<object>(registry, "Get", group);
                if (info == null || !PmGroupRecord(registry, group, out Entity record))
                    return BridgeResponse.Error(404, "group no longer exists");
                string problem = PmGroupValidate(request, record, out string action, out bool dryRun, out string name);
                if (problem != null) return BridgeResponse.Error(400, problem);
                if (PmGroupProperty<bool>(build, "Busy") || PmGroupCall<bool>(registry, "IsRemoving", group)
                    || PmGroupCall<bool>(registry, "IsUngrouped", group)
                    || EntityManager.HasComponent(record, ComponentType.ReadOnly(mod.GetType("Placemaker.Game.Groups.PlacemakerUnderConstruction", true))))
                    return BridgeResponse.Error(409, "group is busy, being removed or already ungrouped");
                // The registry substitutes an empty record when decoding fails.
                // Rename and ungroup would write that substitute over the original.
                if (action != "remove" && action != "stopWater" && PmGroupField<string>(info, "RecipeNameKey") == "Placemaker.Group.Unknown")
                    return BridgeResponse.Error(409, "Placemaker cannot read the group's original recipe");
                if (action == "remove" || action == "ungroup" || action == "edit")
                {
                    var system = World.GetExistingSystemManaged(mod.GetType("Placemaker.Game.Groups.GroupRemovalSystem", true));
                    if (system == null || !system.Enabled)
                        return BridgeResponse.Error(503, "Placemaker group removal system is unavailable");
                }
                if (action == "edit") return PmGroupEdit(request, mod, registry, info, group, record, dryRun);
                return PmGroupChange(registry, info, group, record, action, dryRun, name);
            }
            catch (MissingMemberException)
            {
                return BridgeResponse.Error(503, "this Placemaker version does not expose the requested group operation");
            }
            catch (TargetInvocationException)
            {
                return BridgeResponse.Error(500, "Placemaker operation failed. Inspect groups and job status before retrying.");
            }
        }

        internal static BridgeResponse PmGroupJob(object build)
        {
            object state = PmGroupProperty<object>(build, "Status");
            int id = PmGroupField<int>(state, "GroupId");
            var warnings = PmGroupField<IList>(state, "Warnings");
            var errors = PmGroupField<List<float3>>(state, "ErrorPositions");
            object audit = PmGroupField<object>(state, "Audit");
            return BridgeResponse.Json(new
            {
                phase = PmGroupField<object>(state, "Phase").ToString(),
                active = PmGroupProperty<bool>(build, "Busy"),
                progress = PmGroupField<float>(state, "Progress"),
                group = id > 0 ? (int?)id : null,
                messageKey = PmGroupField<string>(state, "MessageKey"),
                warningCount = warnings?.Count ?? 0, errorCount = errors?.Count ?? 0,
                warnings = warnings?.Cast<object>().Take(20).Select(w => new
                {
                    key = PmGroupField<string>(w, "Key"), severity = PmGroupField<object>(w, "Severity").ToString(),
                    dropped = PmGroupField<bool>(w, "Dropped"),
                }).ToArray(),
                errorPositions = errors?.Take(20).Select(PmGroupPoint).ToArray(),
                audit = audit == null ? null : PmGroupAudit(audit),
                note = "Current or most recent Placemaker build, including UI builds. At most 20 warnings and error positions are shown.",
            });
        }

        // Use the native aggregates. A single entry can represent many omitted
        // objects, and kept collisions are included in built, not leftOut.
        private static object PmGroupAudit(object audit)
        {
            var rows = audit.GetType().GetMethod("Rows", Type.EmptyTypes)?.Invoke(audit, null) as IList;
            var isKept = audit.GetType().Assembly.GetType("Placemaker.Core.Build.AuditReason")
                ?.GetMethod("IsKept", new[] { typeof(string) });
            string Label(string name) => name?.Length > 128 ? name.Substring(0, 128) : name;
            object Top(object row, string field, int limit) =>
                PmGroupField<Dictionary<string, int>>(row, field).OrderByDescending(p => p.Value)
                    .ThenBy(p => p.Key, StringComparer.Ordinal).Take(limit)
                    .Select(p => new { name = Label(p.Key), count = p.Value }).ToArray();
            return new
            {
                planned = PmGroupField<int>(audit, "Planned"), built = PmGroupField<int>(audit, "Built"),
                kept = PmGroupProperty<int>(audit, "Kept"), leftOut = PmGroupProperty<int>(audit, "LeftOut"),
                reasonCount = rows?.Count,
                reasons = rows?.Cast<object>().Take(20).Select(row =>
                {
                    string id = PmGroupField<string>(row, "Reason");
                    return new
                    {
                        reason = Label(id), count = PmGroupField<int>(row, "Count"),
                        kept = isKept == null ? id == "anarchy" : (bool)isKept.Invoke(null, new object[] { id }),
                        byKind = Top(row, "ByKind", 8), byPrefab = Top(row, "ByPrefab", 5),
                        samplePositions = PmGroupField<List<float3>>(row, "Positions")
                            .Where(p => math.all(math.isfinite(p))).Take(3).Select(PmGroupPoint).ToArray(),
                    };
                }).ToArray(),
            };
        }

        // Read the stored values after placement. Never return the full record,
        // which also contains the entire recipe, area and serialized assets.
        internal static object PmStoredParkStats(object registry, int group)
        {
            object record = registry.GetType().GetMethod("GetRecord", new[] { typeof(int) })
                ?.Invoke(registry, new object[] { group });
            object stats = record?.GetType().GetField("ParkStats")?.GetValue(record);
            if (stats == null) return null;
            object settings = PmGroupField<object>(stats, "Settings");
            string[] ids = { "attractiveness", "leisure", "coverageRange", "coverageCapacity", "entertainment", "upkeep" };
            string[] extra = { "visitCapacity", "attractiveness.inGame", "companion", "companion.x", "companion.z", "companion.yaw" };
            Dictionary<string, double> ReadValues(object source, string field, IEnumerable<string> keys)
            {
                var result = new Dictionary<string, double>();
                var values = PmGroupField<Dictionary<string, double>>(source, field);
                foreach (string key in keys)
                    if (values.TryGetValue(key, out double v) && !double.IsInfinity(v) && !double.IsNaN(v))
                        result[key] = v;
                return result;
            }
            return new
            {
                kind = PmGroupField<int>(stats, "Kind"), leisureType = PmGroupField<int>(stats, "LeisureType"),
                enabled = PmGroupProperty<bool>(settings, "Enabled"), keepVanilla = PmGroupField<bool>(settings, "KeepVanilla"),
                overrides = ReadValues(settings, "Overrides", ids),
                applied = ReadValues(stats, "Applied", ids.Concat(extra)),
                note = "Stored stats may exist even when disabled. A companion value of 1 records placement of a park building.",
            };
        }

        private bool PmGroupRecord(object registry, int group, out Entity record)
        {
            object[] args = { group, Entity.Null };
            bool found = (bool)PmGroupMethod(registry, "TryGetRecordEntity", typeof(int), typeof(Entity).MakeByRefType())
                .Invoke(registry, args);
            record = (Entity)args[1];
            return found && record != Entity.Null && EntityManager.Exists(record)
                && !EntityManager.HasComponent<Deleted>(record) && !EntityManager.HasComponent<Temp>(record);
        }

        private static object PmGroupSummary(object registry, object build, object info, int group, Entity record) => new
        {
            group, record = PmGroupId(record), name = PmGroupField<string>(info, "CustomName"),
            recipe = PmGroupField<string>(info, "RecipeId"), recipeNameKey = PmGroupField<string>(info, "RecipeNameKey"),
            memberCount = PmGroupField<int>(info, "MemberCount"), upkeep = PmGroupField<double>(info, "Upkeep"),
            hasWaterSources = PmGroupField<bool>(info, "HasWaterSources"),
            ungrouped = PmGroupCall<bool>(registry, "IsUngrouped", group),
            removing = PmGroupCall<bool>(registry, "IsRemoving", group),
            building = PmGroupCall<bool>(build, "IsBuildingGroup", group),
            hasMissingAssets = PmGroupCall<bool>(registry, "HasMissingAssets", group),
        };

        private BridgeResponse PmGroupList(BridgeRequest request, object registry, object build)
        {
            int offset = 0, limit = 50;
            if ((request.Query.ContainsKey("offset") && (!request.TryGetInt("offset", out offset) || offset < 0))
                || (request.Query.ContainsKey("limit") && (!request.TryGetInt("limit", out limit) || limit < 1 || limit > 200)))
                return BridgeResponse.Error(400, "expected a nonnegative offset and limit of 1-200");
            if (!request.Query.ContainsKey("group"))
            {
                var ids = PmGroupProperty<IReadOnlyCollection<int>>(registry, "AllGroups");
                var groups = new List<object>();
                foreach (int id in ids.Skip(offset).Take(limit))
                {
                    object item = PmGroupCall<object>(registry, "Get", id);
                    if (item != null && PmGroupRecord(registry, id, out var entity))
                        groups.Add(PmGroupSummary(registry, build, item, id, entity));
                }
                return BridgeResponse.Json(new { total = ids.Count, offset, returned = groups.Count, groups,
                    nextOffset = offset < ids.Count - limit ? (int?)(offset + limit) : null });
            }
            if (!request.TryGetInt("group", out int group) || group <= 0)
                return BridgeResponse.Error(400, "provide a positive group ID");
            object info = PmGroupCall<object>(registry, "Get", group);
            if (info == null || !PmGroupRecord(registry, group, out Entity record))
                return BridgeResponse.Error(404, "group no longer exists");
            object receipt = PmGroupCall<object>(registry, "GetReceipt", group);
            object recipe = receipt == null ? null : PmGroupField<object>(receipt, "Recipe");
            object shape = receipt == null ? null : PmGroupField<object>(receipt, "Area");
            object root = recipe == null ? null : PmGroupField<object>(recipe, "Root");
            var ring = shape == null ? null : PmGroupField<float3[]>(shape, "Ring");
            var all = new List<Entity>();
            PmGroupMethod(registry, "GetMembers", typeof(int), typeof(List<Entity>)).Invoke(registry, new object[] { group, all });
            var members = all.Skip(offset).Take(limit).Select(e => new
            {
                entity = PmGroupId(e), prefab = PrefabNameOf(e),
                position = EntityManager.HasComponent<Game.Objects.Transform>(e)
                    ? PmGroupPoint(EntityManager.GetComponentData<Game.Objects.Transform>(e).m_Position) : null,
            }).ToArray();
            return BridgeResponse.Json(new
            {
                group, record = PmGroupId(record), summary = PmGroupSummary(registry, build, info, group, record),
                parkStats = PmStoredParkStats(registry, group),
                layer = root == null ? null : PmGroupField<string>(root, "Layer"),
                seed = root == null ? null : (uint?)PmGroupField<uint>(root, "Seed"),
                settings = root == null ? null : PmGroupSettings(PmGroupField<object>(root, "Settings")),
                points = ring?.Take(256).Select(PmGroupPoint).ToArray(), pointCount = ring?.Length ?? 0,
                missingAssets = PmGroupCall<IReadOnlyList<string>>(registry, "MissingAssets", group).Take(50).ToArray(),
                stats = PmGroupField<IList>(info, "Stats").Cast<object>().Take(50).Select(s => new
                {
                    key = PmGroupField<string>(s, "Key"), value = PmGroupField<double>(s, "Value"),
                    unit = PmGroupField<string>(s, "Unit"),
                }).ToArray(),
                totalIncludingAuxiliary = all.Count, members, offset, returned = members.Length,
                nextOffset = offset < all.Count - limit ? (int?)(offset + limit) : null,
            });
        }

        // Return only scalar settings and string selections, never native or mod objects.
        internal static Dictionary<string, object> PmGroupSettings(object settings)
        {
            var values = PmGroupField<Dictionary<string, object>>(settings, "Values");
            var result = new Dictionary<string, object>();
            foreach (var pair in values)
            {
                if (pair.Value is bool or int or uint or float or double || pair.Value is string text && text.Length <= 1024)
                    result[pair.Key] = pair.Value;
                else if (pair.Value is string[] selections && selections.Length <= 64 && selections.All(s => s?.Length <= 256))
                    result[pair.Key] = selections;
            }
            return result;
        }

        // Placemaker can reuse a deleted group's integer ID. Require the current
        // record entity and its version for commits, including renames.
        internal static string PmGroupValidate(BridgeRequest request, Entity record,
            out string action, out bool dryRun, out string name)
        {
            request.Query.TryGetValue("action", out action);
            request.Query.TryGetValue("name", out name);
            dryRun = true;
            if (request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out dryRun))
                return "dryRun must be true or false";
            if (request.Query.TryGetValue("record", out string expected))
            {
                if (record == Entity.Null || expected != PmGroupId(record)) return "stale record. Refresh group details";
            }
            else if (!dryRun) return "record index:version required for changes";
            if (action != "remove" && action != "rename" && action != "ungroup" && action != "stopWater" && action != "edit")
                return "expected action rename, remove, ungroup, stopWater or edit";
            if (action == "rename")
            {
                name = name?.Trim();
                if (string.IsNullOrEmpty(name) || name.Length > 120 || name.Any(char.IsControl))
                    return "provide a name of 1-120 printable characters";
            }
            else if (name != null) return "name applies only to rename";
            bool seed = request.Query.TryGetValue("seed", out string rawSeed);
            bool settings = request.Query.ContainsKey("settings");
            bool confirm = request.Query.TryGetValue("confirmReplace", out string replace);
            bool changes = request.Query.ContainsKey("allowChanges");
            if (action != "edit") return seed || settings || confirm || changes ? "unexpected edit parameters" : null;
            if (changes && !request.TryGetBool("allowChanges", out _)) return "allowChanges must be true or false";
            if (!seed && !settings) return "edit requires seed or settings";
            if (seed && !uint.TryParse(rawSeed, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                return "seed must be an unsigned 32-bit integer";
            if (confirm && !bool.TryParse(replace, out _)) return "confirmReplace must be true or false";
            if (!dryRun && (!confirm || !bool.Parse(replace)))
                return "confirmReplace=true required. Placemaker removes the original before validating the replacement";
            return null;
        }

        internal static BridgeResponse PmGroupChange(object registry, object info, int group, Entity record,
            string action, bool dryRun, string name)
        {
            bool water = PmGroupField<bool>(info, "HasWaterSources");
            if (action == "stopWater" && !water) return BridgeResponse.Error(409, "group has no active water sources");
            int stopped = 0;
            string previousName = PmGroupField<string>(info, "CustomName");
            if (!dryRun)
            {
                switch (action)
                {
                    case "remove":
                        if (!PmGroupCall<bool>(registry, "RequestRemove", group))
                            return BridgeResponse.Error(409, "Placemaker declined group removal");
                        break;
                    case "ungroup":
                        if (!PmGroupCall<bool>(registry, "Ungroup", group))
                            return BridgeResponse.Error(409, "Placemaker declined ungrouping");
                        break;
                    case "rename":
                        PmGroupMethod(registry, "Rename", typeof(int), typeof(string)).Invoke(registry, new object[] { group, name });
                        object updated = PmGroupCall<object>(registry, "Get", group);
                        if (updated == null || PmGroupField<string>(updated, "CustomName") != name)
                            return BridgeResponse.Error(500, "rename not verified. Refresh groups before retrying");
                        break;
                    case "stopWater":
                        var stop = registry.GetType().GetMethod("StopWater", BindingFlags.Instance | BindingFlags.NonPublic
                            | BindingFlags.ExactBinding, null, new[] { typeof(int) }, null);
                        if (stop == null || stop.ReturnType != typeof(int))
                            return BridgeResponse.Error(503, "water control unavailable");
                        stopped = (int)stop.Invoke(registry, new object[] { group });
                        if (stopped <= 0) return BridgeResponse.Error(409, "no water sources were stopped");
                        break;
                    default: return BridgeResponse.Error(400, "unknown group action");
                }
            }
            return BridgeResponse.Json(new
            {
                group, record = PmGroupId(record), action, dryRun, previousName, name,
                memberCount = PmGroupField<int>(info, "MemberCount"), hasWaterSources = water,
                removalRequested = !dryRun && action == "remove", ungroupRequested = !dryRun && action == "ungroup",
                renamed = !dryRun && action == "rename", waterSourcesStopped = stopped,
                note = action == "remove" ? "Removes the group's pieces asynchronously. Verify in the group list. Street splits or terrain changes may remain."
                    : action == "ungroup" ? "Dissolves the group into individual city pieces. This cannot be undone."
                    : action == "stopWater" ? "Removes only the water sources owned by this group." : null,
            });
        }

        private BridgeResponse PmGroupEdit(BridgeRequest request, Assembly mod, object registry, object info, int group,
            Entity record, bool dryRun)
        {
            if (PmGroupCall<bool>(registry, "HasMissingAssets", group))
                return BridgeResponse.Error(409, "restore the group's missing assets before editing");
            // GetReceipt returns a deep clone. Never change the registry's live record.
            object receipt = PmGroupCall<object>(registry, "GetReceipt", group);
            if (receipt == null) return BridgeResponse.Error(409, "group has no editable recipe and boundary");
            object recipe = PmGroupField<object>(receipt, "Recipe");
            object shape = PmGroupField<object>(receipt, "Area");
            if (recipe == null || shape == null)
                return BridgeResponse.Error(409, "Placemaker could not clone the original recipe and boundary");
            object root = PmGroupField<object>(recipe, "Root");
            var seed = root?.GetType().GetField("Seed");
            if (seed?.FieldType != typeof(uint)) return BridgeResponse.Error(409, "group has no editable root layer");
            uint originalSeed = (uint)seed.GetValue(root);
            if (request.Query.TryGetValue("seed", out var rawSeed))
                seed.SetValue(root, uint.Parse(rawSeed, CultureInfo.InvariantCulture));
            var applied = new Dictionary<string, object>();
            bool changed = originalSeed != (uint)seed.GetValue(root);
            if (request.Query.TryGetValue("settings", out var raw))
            {
                var original = new Dictionary<string, object>(
                    PmGroupField<Dictionary<string, object>>(PmGroupField<object>(root, "Settings"), "Values"));
                string error = PmProjectSettings(mod, recipe, raw, out applied);
                if (error != null) return BridgeResponse.Error(400, error);
                changed |= applied.Any(pair => !original.TryGetValue(pair.Key, out object old)
                    || !(bool)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Core.Tool.DesignEditor"), "ValueEquals", old, pair.Value));
            }
            if (!changed) return BridgeResponse.Error(400, "specify a different seed or setting");
            request.TryGetBool("allowChanges", out bool allowChanges);
            return PmProjectPlan(mod, recipe, shape, dryRun, group, new
            {
                settings = applied, seed = (uint)seed.GetValue(root), replaceGroup = group, record = PmGroupId(record),
                warning = "Placemaker removes the original before validating the replacement. Save first."
            }, PmGroupField<string>(info, "CustomName"), allowChanges);
        }
    }
}
