using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Common;
using Game.Input;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        internal sealed class PlatterControlInput
        {
            internal static readonly string[] Modes = { "ZoneSide", "RoadSide", "ParcelEdge", "ParcelFrontAlign" };
            internal const string Confirmation = "REMOVE ALL EMPTY PLATTER PARCELS";
            internal const string IconConfirmation = "REMOVE ALL OWNERLESS ICONS INCLUDING OTHER MODS";
            internal const int IconLimit = 128;
            internal bool Inspect, DryRun = true, Activate, Release;
            internal string Action;
            internal Entity Parcel;
            internal HashSet<string> Expected;
            internal JObject Changes = new JObject();
            internal bool Selection => Changes["preZone"] != null || Changes["width"] != null || Changes["depth"] != null;

            internal bool ReviewedIcons(string[] current) => !DryRun && Action == "removeOrphanIcons" &&
                current.Length > 0 && current.Length <= IconLimit && Expected?.Count == current.Length && Expected.SetEquals(current);

            private static bool Id(JToken token, out Entity id)
            {
                id = Entity.Null;
                return token?.Type == JTokenType.String && TryParseEntityRef((string)token, out id)
                    && id.Index > 0 && id.Version > 0 && PlatterRef(id) == (string)token;
            }

            internal string Parse(BridgeRequest request)
            {
                if (request.Query.Count != 0) return "Platter controls do not take query arguments";
                Inspect = request.Method == "GET" && request.Path == "/platter/controls";
                if (Inspect) return string.IsNullOrEmpty(request.Body) ? null : "GET does not take a body";
                if (request.Method != "POST" || request.Path != "/build/platter/controls"
                    || string.IsNullOrEmpty(request.Body) || request.Body.Length > 8192)
                    return "provide a small JSON object via POST /build/platter/controls";
                JObject body;
                try
                {
                    body = JObject.Parse(request.Body, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                }
                catch (JsonException) { return "invalid Platter controls JSON"; }
                foreach (var key in new[] { "dryRun", "activateTool", "releaseTool" })
                    if (body[key] != null && body[key].Type != JTokenType.Boolean) return key + " must be boolean";
                DryRun = (bool?)body["dryRun"] ?? true;
                if (body["action"] != null)
                {
                    if (body["action"].Type != JTokenType.String) return "provide one Platter action";
                    Action = (string)body["action"];
                    bool parcel = Action == "selectParcel" || Action == "startRelocate";
                    bool icons = Action == "removeOrphanIcons";
                    bool confirm = (Action == "removeAllParcels" || icons) && !DryRun;
                    string list = icons ? "iconIds" : "parcelIds";
                    foreach (var p in body.Properties())
                        if (p.Name != "action" && p.Name != "dryRun" && !(parcel && p.Name == "parcel")
                            && !(confirm && (p.Name == "confirmation" || p.Name == list))) return "unexpected action option";
                    if (parcel) return Id(body["parcel"], out Parcel) ? null : "supply a current parcel index:version";
                    if (confirm)
                    {
                        if (body["confirmation"]?.Type != JTokenType.String || (string)body["confirmation"] != (icons ? IconConfirmation : Confirmation)
                            || !(body[list] is JArray ids) || ids.Count < 1 || ids.Count > (icons ? IconLimit : 128))
                            return "explicit removal confirmation and reviewed " + list + " required";
                        Expected = new HashSet<string>();
                        foreach (var item in ids)
                            if (!Id(item, out _) || !Expected.Add((string)item)) return "invalid or duplicate ID in " + list;
                    }
                    if (Action == "showTutorial" || Action == "dismissTutorial" || Action == "showChangelog" ||
                        Action == "dismissChangelog" || Action == "markChangelogRead" || Action == "createFromZone" || Action == "removeAllParcels"
                        || icons || (Action == "inspectOrphanIcons" && DryRun)) return null;
                    return "unsupported Platter action";
                }
                foreach (var p in body.Properties())
                    if (p.Name != "changes" && p.Name != "activateTool" && p.Name != "releaseTool" && p.Name != "dryRun")
                        return "unknown control option";
                Activate = (bool?)body["activateTool"] ?? false;
                Release = (bool?)body["releaseTool"] ?? false;
                if (Release) return Activate || body["changes"] != null ? "releaseTool must be used alone" : null;
                if (body["changes"] != null && !(body["changes"] is JObject)) return "changes must be an object";
                Changes = (JObject)body["changes"] ?? new JObject();
                if (Changes.Count == 0 && !Activate) return "supply changes or activateTool";
                foreach (var p in Changes.Properties())
                {
                    var v = p.Value;
                    switch (p.Name)
                    {
                        case "allowSpawning": case "renderParcels": case "enableOverlayForTools":
                        case "showContourLines": case "showZones":
                            if (v.Type != JTokenType.Boolean) return p.Name + " must be boolean";
                            break;
                        case "width": case "depth":
                            if (v.Type != JTokenType.Integer || !int.TryParse((string)v, out int n) ||
                                (p.Name == "width" ? n < 1 || n > 8 : n < 2 || n > 6)) return "invalid lot dimensions";
                            break;
                        case "preZone":
                            if (v.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)v) || ((string)v).Length > 128)
                                return "provide an exact zone name or None";
                            if ((string)v == "None") p.Value = "PlatterUnzoned";
                            break;
                        case "setback":
                            if ((v.Type != JTokenType.Integer && v.Type != JTokenType.Float) || !((double)v >= 0 && (double)v <= 8))
                                return "setback must be 0..8 metres";
                            p.Value = (float)v;
                            break;
                        case "snapModes":
                            if (!(v is JArray modes) || modes.Count > Modes.Length
                                || modes.Any(t => t.Type != JTokenType.String || !Modes.Contains((string)t))
                                || modes.Values<string>().Distinct().Count() != modes.Count) return "invalid or duplicate snap mode";
                            p.Value = new JArray(Modes.Where(modes.Values<string>().Contains));
                            break;
                        default: return "unknown or read-only Platter control";
                    }
                }
                return !DryRun && Selection && !Activate ? "changing a parcel selection requires activateTool=true" : null;
            }
        }

        private const BindingFlags PlatterPrivate = BindingFlags.Instance | BindingFlags.NonPublic;

        private static object PlatterField(object target, string name) =>
            target.GetType().GetField(name, PlatterPrivate).GetValue(target);

        internal static object PlatterZoneRow(object row) => new
        {
            index = (int)PmProjectApi.Read(row, "Index"), name = PmProjectApi.Text(row, "Name"),
            areaType = PmProjectApi.Text(row, "AreaType"), thumbnail = PmProjectApi.Text(row, "Thumbnail"),
            group = PlatterRef((Entity)PmProjectApi.Read(row, "Group")),
            assetPacks = ((IEnumerable<Entity>)PmProjectApi.Read(row, "AssetPacks")).Select(PlatterRef).ToArray(),
        };

        private static object PlatterZoneCategory(object row, bool group)
        {
            var prefab = (UnityEngine.Object)PmProjectApi.Read(row, "Prefab");
            return new
            {
                entity = PlatterRef((Entity)PmProjectApi.Read(row, "Entity")),
                name = prefab != null ? prefab.name : null, icon = PmProjectApi.Text(row, "Icon"),
                priority = group ? (int?)PmProjectApi.Read(row, "Priority") : null,
            };
        }

        // Resolve all handlers before applying any of the requested values.
        internal static Action PlatterSetter<T>(object target, string method, T value)
        {
            var setter = target.GetType().GetMethod(method, PlatterPrivate | BindingFlags.Public,
                null, new[] { typeof(T) }, null) ?? throw new MissingMethodException(method);
            var callback = (Action<T>)Delegate.CreateDelegate(typeof(Action<T>), target, setter);
            return () => callback(value);
        }

        private static object PlatterBindings(object ui)
        {
            var keys = new Dictionary<string, object>();
            foreach (string field in new[] { "OpenPlatterPanel", "ToggleRender", "ToggleSpawn",
                "BlockDepthIncreaseAction", "BlockDepthDecreaseAction", "BlockWidthIncreaseAction", "BlockWidthDecreaseAction",
                "BlockDepthAction", "BlockWidthAction", "BlockSizeAction", "SetbackAction" })
            {
                if (PlatterField(ui, "m_" + field) is ProxyAction action)
                    keys[field] = action.bindings.Select(b => new { b.actionName, b.path, modifiers = b.modifiers.Select(m => m.m_Path).ToArray() }).ToArray();
            }
            return keys;
        }

        private BridgeResponse PlatterControls(BridgeRequest request, Assembly platter)
        {
            var input = new PlatterControlInput();
            string issue = input.Parse(request);
            if (issue != null) return BridgeResponse.Error(400, issue);
            bool writing = false;
            try
            {
                object Existing(string name) => World.GetExistingSystemManaged(platter.GetType("Platter.Systems." + name, true));
                var settings = platter.GetType("Platter.PlatterMod").GetProperty("Settings", PlatterPrivate)
                    .GetValue(PmProjectApi.Read(platter.GetType("Platter.PlatterMod"), "Instance"));
                var ui = Existing("P_UISystem");
                var snap = Existing("P_SnapSystem");
                var factory = Existing("P_PrefabsCreateSystem");
                var cache = Existing("P_ZoneCacheSystem");
                var spawn = Existing("P_AllowSpawnSystem");
                var tools = World.GetExistingSystemManaged<ToolSystem>();
                var standard = World.GetExistingSystemManaged<DefaultToolSystem>();
                if (settings == null || ui == null || snap == null || cache == null || factory == null || spawn == null ||
                    standard == null || tools?.activeTool == null) return BridgeResponse.Error(409, "Platter controls unavailable");
                var zones = (IDictionary)PmProjectApi.Read(cache, "ZoneUIData");
                string Name(ushort index) => zones[index] is object z ? PmProjectApi.Text(z, "Name") : null;
                var limits = (int4)PmProjectApi.Read(factory.GetType(), "AvailableParcelLotSizes");
                float min = (float)PmProjectApi.Read(snap.GetType(), "MinSnapDistance");
                float max = (float)PmProjectApi.Read(snap.GetType(), "MaxSnapDistance");
                Type modeType = snap.GetType().GetNestedType("SnapMode");
                int Bit(string mode) => Convert.ToInt32(Enum.Parse(modeType, mode));
                bool Active() => (bool)ui.GetType().GetProperty("CurrentlyUsingParcelsInObjectTool", PlatterPrivate).GetValue(ui);
                bool Moving() => Active() && ((ObjectToolSystem)tools.activeTool).actualMode == ObjectToolSystem.Mode.Move;
                var activeZone = tools.activeTool is ZoneToolSystem ? tools.activePrefab as ZonePrefab : null;
                bool ZoneAvailable(string name, out ushort index)
                {
                    index = 0;
                    if (name == null || !TryFindPrefabByName(ZonePrefabQuery, name, out var prefab, out var asset)
                        || asset.name != name || IsLocked(prefab) || !EntityManager.IsComponentEnabled<PrefabData>(prefab))
                        return false;
                    index = EntityManager.GetComponentData<ZoneData>(prefab).m_ZoneType.m_Index;
                    var available = (NativeHashMap<ushort, Entity>)PmProjectApi.Read(cache, "ZonePrefabs");
                    return Name(index) == name && available.TryGetValue(index, out var registered) && registered == prefab;
                }
                object Binding(string name) => PlatterField(ui, "m_" + name + "Binding");
                int Count(string field) => ((EntityQuery)PlatterField(spawn, field)).CalculateEntityCount();
                JObject Current()
                {
                    var size = (int2)PmProjectApi.Read(ui, "SelectedParcelSize");
                    int flags = Convert.ToInt32(PmProjectApi.Read(snap, "CurrentSnapMode"));
                    return JObject.FromObject(new
                    {
                        width = size.x, depth = size.y,
                        preZone = Name(((ZoneType)PmProjectApi.Read(ui, "PreZoneType")).m_Index),
                        allowSpawning = (bool)PmProjectApi.Read(settings, "AllowSpawn"),
                        renderParcels = (bool)PmProjectApi.Read(settings, "RenderParcels"),
                        enableOverlayForTools = (bool)PmProjectApi.Read(settings, "EnableOverlayForTools"),
                        showContourLines = (bool)PmProjectApi.Read(ui, "ShowContourLines"),
                        showZones = (bool)PmProjectApi.Read(ui, "ShowZones"),
                        snapModes = PlatterControlInput.Modes.Where(m => (flags & Bit(m)) != 0).ToArray(),
                        setback = (float)PmProjectApi.Read(snap, "CurrentSnapSetback")
                    });
                }
                bool Tutorial() => !(bool)PmProjectApi.Read(settings, "Modals_FirstLaunchTutorial");
                bool Changelog() => (bool)PmProjectApi.Read(Binding("ModalChangelog"), "Value");
                object Status() => new
                {
                    activeTool = tools.activeTool.GetType().Name, platterActive = Active(), activeZone = activeZone?.name,
                    objectMode = Active() ? ((ObjectToolSystem)tools.activeTool).actualMode.ToString() : null,
                    selected = PlatterRef(tools.selected), moving = Moving() ? PlatterRef((Entity)PlatterField(tools.activeTool, "m_MovingObject")) : null,
                    tutorialVisible = Tutorial(), changelogVisible = Changelog(),
                    currentChangelogVersion = PmProjectApi.Read(Binding("CurrentChangelogVersion"), "Value"),
                    lastViewedChangelogVersion = PmProjectApi.Read(Binding("LastViewedChangelogVersion"), "Value"),
                    spawnable = Count("m_SpawnableQuery"), nonSpawnable = Count("m_NotSpawnableQuery")
                };
                var before = Current();
                if (input.Inspect) return BridgeResponse.Json(new
                {
                    current = before, status = Status(),
                    limits = new { minWidth = limits.x, maxWidth = limits.z, minDepth = limits.y, maxDepth = limits.w,
                        minSetback = min, maxSetback = max, snapModes = PlatterControlInput.Modes },
                    zones = zones.Keys.Cast<ushort>().Select(Name).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                    zoneData = PmProjectApi.Items(Binding("ZoneData"), "Value").Select(PlatterZoneRow).ToArray(),
                    assetPacks = PmProjectApi.Items(Binding("AssetPackData"), "Value").Select(p => PlatterZoneCategory(p, false)).ToArray(),
                    zoneGroups = PmProjectApi.Items(Binding("ZoneGroupData"), "Value").Select(g => PlatterZoneCategory(g, true)).ToArray(),
                    enableToolButtons = PmProjectApi.Read(Binding("EnableToolButtons"), "Value"),
                    enableCreateFromZone = PmProjectApi.Read(Binding("EnableCreateFromZone"), "Value"),
                    enableSnappingOptions = PmProjectApi.Read(Binding("EnableSnappingOptions"), "Value"),
                    hotkeys = PlatterBindings(ui),
                    toolMode = Enum.GetName(ui.GetType().GetNestedType("PlatterToolMode"), PmProjectApi.Read(Binding("ToolMode"), "Value")),
                    note = "Platter 1.7's Plop/RoadEdge switch has no gameplay handler. Use the actual objectMode and snapModes."
                });

                var edits = new List<Action>();
                Func<bool> verify = () => true;
                var changes = input.Changes;
                if (!input.DryRun && GridToolsBusy()) return BridgeResponse.Error(409, "construction tools busy");
                if (input.Action is "inspectOrphanIcons" or "removeOrphanIcons")
                    return PlatterIcons(input, settings, tools.activeTool == standard);
                if (input.Action == "removeAllParcels")
                    return PlatterClearPreview(input, platter, settings, tools.activeTool == standard);
                if (input.Release)
                {
                    if (!Active()) return BridgeResponse.Error(409, "only the active Platter tool can be released");
                    edits.Add(() => tools.activeTool = standard);
                    verify = () => tools.activeTool == standard;
                }
                else if (input.Action != null)
                {
                    switch (input.Action)
                    {
                        case "createFromZone":
                            if (activeZone == null || !ZoneAvailable(activeZone.name, out ushort zoneIndex)
                                || !PlatterPair(platter, factory, (int2)PmProjectApi.Read(ui, "SelectedParcelSize"), out _, out _, out _))
                                return BridgeResponse.Error(409, "select an available Platter zone in the game's zoning tool first");
                            edits.Add((Action)Delegate.CreateDelegate(typeof(Action), ui,
                                ui.GetType().GetMethod("HandleCreateParcelWithZone", PlatterPrivate)));
                            verify = () => Active() && ((ZoneType)PmProjectApi.Read(ui, "PreZoneType")).m_Index == zoneIndex;
                            break;
                        case "selectParcel":
                        case "startRelocate":
                            var id = input.Parcel;
                            bool Is(Type component) => EntityManager.HasComponent(id, ComponentType.ReadOnly(component));
                            Type Component(string s) => platter.GetType("Platter.Components." + s, true);
                            if (!EntityManager.Exists(id) || EntityManager.HasComponent<Deleted>(id) || EntityManager.HasComponent<Temp>(id)
                                || !Is(Component("Parcel")) || !Is(Component("Initialized")) || Is(Component("ParcelPlaceholder"))
                                || !EntityManager.HasComponent<PrefabRef>(id) || !EntityManager.HasComponent<Game.Objects.Transform>(id))
                                return BridgeResponse.Error(404, "missing, stale or uninitialized Platter parcel");
                            if (input.Action == "selectParcel")
                            {
                                edits.Add(PlatterSetter(Existing("P_BuildingInfoPanelSystem"), "SelectEntity", id));
                                verify = () => tools.selected == id;
                                break;
                            }
                            if (tools.activeTool != standard) return BridgeResponse.Error(409, "leave the current tool before starting relocation");
                            var check = PlatterEmptyCheck(platter, id);
                            if (check.Status != 200) return check;
                            edits.Add(PlatterSetter(Existing("P_ParcelInfoPanelSystem"), "OnRelocate", id));
                            verify = () => Moving() && (Entity)PlatterField(tools.activeTool, "m_MovingObject") == id;
                            break;
                        case "showTutorial":
                            edits.Add(PlatterSetter(settings, "set_ResetTutorial", true));
                            verify = Tutorial;
                            break;
                        case "dismissTutorial":
                            edits.Add(PlatterSetter(ui, "HandleModalDismiss", "first_launch"));
                            verify = () => !Tutorial();
                            break;
                        case "showChangelog":
                        case "dismissChangelog":
                            bool open = input.Action == "showChangelog";
                            edits.Add(PlatterSetter(Binding("ModalChangelog"), "UpdateCallback", open));
                            verify = () => Changelog() == open;
                            break;
                        case "markChangelogRead":
                            uint version = (uint)PmProjectApi.Read(Binding("CurrentChangelogVersion"), "Value");
                            object viewed = Binding("LastViewedChangelogVersion");
                            edits.Add(PlatterSetter(viewed, "UpdateCallback", version));
                            verify = () => (uint)PmProjectApi.Read(viewed, "Value") == version &&
                                (uint)PmProjectApi.Read(settings, "LastViewedChangelogVersion") == version;
                            break;
                        default: return BridgeResponse.Error(400, "unknown Platter action");
                    }
                }
                else
                {
                    if (input.Selection || input.Activate)
                    {
                        if ((tools.activeTool != standard && !Active()) || Moving())
                            return BridgeResponse.Error(409, "leave the current tool before selecting a parcel");
                        int2 size = new int2((int)(changes["width"] ?? before["width"]), (int)(changes["depth"] ?? before["depth"]));
                        if (math.any(size < limits.xy) || math.any(size > limits.zw)
                            || !PlatterPair(platter, factory, size, out _, out _, out _))
                            return BridgeResponse.Error(409, "selected parcel size unavailable or locked");
                        string zone = (string)(changes["preZone"] ?? before["preZone"]);
                        if (!ZoneAvailable(zone, out ushort index))
                            return BridgeResponse.Error(409, "unknown, locked or unavailable Platter pre-zone");
                        if (changes["width"] != null) edits.Add(PlatterSetter(ui, "SetBlockWidth", size.x));
                        if (changes["depth"] != null) edits.Add(PlatterSetter(ui, "SetBlockDepth", size.y));
                        if (changes["preZone"] != null) edits.Add(PlatterSetter(ui, "SetPreZone", (int)index));
                        if (!input.Selection)
                            edits.Add((Action)Delegate.CreateDelegate(typeof(Action), ui, ui.GetType().GetMethod("OpenPlatterPanel", PlatterPrivate)));
                        verify = Active;
                    }
                    if (changes["snapModes"] is JArray modes)
                        edits.Add(PlatterSetter(ui, "SetSnapModes", modes.Values<string>().Select(Bit).ToArray()));
                    if (changes["setback"] != null)
                    {
                        float value = (float)changes["setback"];
                        if (value < min || value > max) return BridgeResponse.Error(400, "setback outside installed limits");
                        edits.Add(PlatterSetter(ui, "SetSnapSpacing", value));
                    }
                    if (changes["showContourLines"] != null) edits.Add(PlatterSetter(ui, "SetShowContourLines", (bool)changes["showContourLines"]));
                    if (changes["showZones"] != null) edits.Add(PlatterSetter(ui, "SetShowZones", (bool)changes["showZones"]));
                    if (changes["renderParcels"] != null) edits.Add(PlatterSetter(ui, "SetRenderParcels", (bool)changes["renderParcels"]));
                    if (changes["enableOverlayForTools"] != null)
                        edits.Add(PlatterSetter(settings, "set_EnableOverlayForTools", (bool)changes["enableOverlayForTools"]));
                    if (changes["allowSpawning"] != null) edits.Add(PlatterSetter(ui, "SetAllowSpawning", (bool)changes["allowSpawning"]));
                }
                if (input.DryRun) return BridgeResponse.Json(new
                {
                    dryRun = true, applied = false, action = input.Action, parcel = PlatterRef(input.Parcel),
                    current = before, changes, status = Status(), requiresActivation = input.Selection,
                    activatesTool = input.Selection || input.Activate || input.Action == "startRelocate" || input.Action == "createFromZone",
                    releasesTool = input.Release,
                    updatesAllParcels = changes["allowSpawning"] != null
                });
                writing = true;
                foreach (var edit in edits) edit();
                var after = Current();
                bool verified = verify() && changes.Properties().All(p => JToken.DeepEquals(p.Value, after[p.Name]))
                    && (changes["allowSpawning"] == null || Count((bool)changes["allowSpawning"] ? "m_NotSpawnableQuery" : "m_SpawnableQuery") == 0);
                if (!verified) return BridgeResponse.Error(409, "Platter did not confirm every change. Read current controls before retrying.");
                return BridgeResponse.Json(new { dryRun = false, applied = true, verified, action = input.Action,
                    parcel = PlatterRef(input.Parcel), before, current = after, status = Status() });
            }
            catch (Exception)
            {
                return BridgeResponse.Error(409, writing
                    ? "Platter control changes may be partial. Inspect controls before retrying."
                    : "Platter controls or expected native bindings are unavailable");
            }
        }

        private BridgeResponse PlatterEmptyCheck(Assembly platter, Entity id) => PlatterEdit(new BridgeRequest
        {
            Method = "POST", Path = "/build/platter/edit",
            Query = { ["action"] = "remove", ["parcel"] = PlatterRef(id), ["dryRun"] = "true" }
        }, platter);

        // Match P_UninstallSystem.RemoveIcons, including temporary and already
        // deleted entities. Never submit a filtered subset to the all-icons action.
        private BridgeResponse PlatterIcons(PlatterControlInput input, object settings, bool defaultTool)
        {
            using var query = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Game.Notifications.Icon>(), ComponentType.ReadOnly<Owner>());
            using var icons = query.ToEntityArray(Allocator.Temp);
            using var owners = query.ToComponentDataArray<Owner>(Allocator.Temp);
            const int limit = PlatterControlInput.IconLimit;
            var targets = new List<Entity>();
            int count = 0;
            bool stable = true;
            for (int i = 0; i < owners.Length; i++)
            {
                if (owners[i].m_Owner != Entity.Null) continue;
                if (++count > limit) continue;
                var id = icons[i];
                targets.Add(id);
                if (id.Index <= 0 || id.Version <= 0 || EntityManager.HasComponent<Deleted>(id)
                    || EntityManager.HasComponent<Temp>(id)) stable = false;
            }
            string[] ids = targets.Select(PlatterRef).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            bool canRemove = count > 0 && count <= limit && stable && defaultTool && World == World.DefaultGameObjectInjectionWorld;
            if (input.DryRun) return BridgeResponse.Json(new
            {
                action = input.Action, dryRun = true, applied = false, orphanIcons = count, iconIds = ids,
                truncated = count > limit, canRemove, confirmation = canRemove ? PlatterControlInput.IconConfirmation : null,
                warning = "Platter removes ALL ownerless game icons, including possible icons from other mods. Their origin cannot be verified.",
            });
            if (!canRemove || !input.ReviewedIcons(ids))
                return BridgeResponse.Error(409, "preview again with the default tool. All 1..128 ownerless icons must be stable and match the reviewed IDs");
            try
            {
                PlatterSetter(settings, "set_RemoveIcons", true)();
                foreach (var id in targets)
                    if (EntityManager.Exists(id) && !EntityManager.HasComponent<Deleted>(id))
                        return BridgeResponse.Error(409, "icon removal incomplete. Inspect ownerless icons before retrying");
                return BridgeResponse.Json(new { action = input.Action, dryRun = false, applied = true, markedDeleted = count, iconIds = ids });
            }
            catch (Exception) { return BridgeResponse.Error(409, "icon removal may be partial. Inspect ownerless icons before retrying"); }
        }

        // The native uninstall action affects every parcel, including any
        // temporary ones. Check the same query and refuse any unsafe member.
        private BridgeResponse PlatterClearPreview(PlatterControlInput input, Assembly platter, object settings, bool defaultTool)
        {
            using var query = EntityManager.CreateEntityQuery(ComponentType.ReadOnly(platter.GetType("Platter.Components.Parcel", true)));
            int total = query.CalculateEntityCount();
            if (!defaultTool || World != World.DefaultGameObjectInjectionWorld || total > 128)
                return BridgeResponse.Error(409, "requires the default tool and at most 128 parcels to verify individually");
            using var entities = query.ToEntityArray(Allocator.Temp);
            var ids = entities.ToArray().Select(PlatterRef).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            if (!input.DryRun && !input.Expected.SetEquals(ids))
                return BridgeResponse.Error(409, "parcel list changed. Preview the affected parcels again");
            foreach (Entity id in entities)
            {
                if (EntityManager.HasComponent<Deleted>(id) || EntityManager.HasComponent<Temp>(id) ||
                    PlatterEmptyCheck(platter, id).Status != 200)
                    return BridgeResponse.Error(409, "cannot safely remove every parcel. Inspect parcel " + PlatterRef(id));
            }
            if (input.DryRun)
                return BridgeResponse.Json(new { dryRun = true, applied = false, total, parcelIds = ids,
                    confirmation = PlatterControlInput.Confirmation, warning = "Removes ALL Platter parcels and their zoning blocks." });
            try
            {
                PlatterSetter(settings, "set_RemoveParcels", true)();
                foreach (var id in entities)
                    if (EntityManager.Exists(id) && !EntityManager.HasComponent<Deleted>(id))
                        return BridgeResponse.Error(409, "removal incomplete. Inspect parcels before retrying");
                return BridgeResponse.Json(new { dryRun = false, applied = true, markedDeleted = total, parcelIds = ids });
            }
            catch (Exception) { return BridgeResponse.Error(409, "removal may be partial. Inspect parcels before retrying"); }
        }
    }
}
