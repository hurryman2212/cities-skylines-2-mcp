using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Game.Common;
using Game.Net;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        internal sealed class StudioCommand
        {
            public string Action, Material, Part = "roadway", Shape = "round";
            public string MakerSettings;
            public float Size = 8f, Strength = 1f, Softness, Angle, Scale = 1f;
            public float2[] Points;
            public readonly List<Entity> Roads = new List<Entity>();
            public long Stamp;
            public bool DryRun = true;

            private static bool Number(BridgeRequest request, string key, ref float value, float min, float max)
            {
                return !request.Query.ContainsKey(key)
                    || (request.TryGetFloat(key, out value) && math.isfinite(value) && value >= min && value <= max);
            }

            private static bool Coordinate(BridgeRequest request, string key, out float value) =>
                request.TryGetFloat(key, out value) && math.isfinite(value) && math.abs(value) <= kWorldHalfSize;

            public string Parse(BridgeRequest request)
            {
                if (request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out DryRun))
                    return "dryRun must be true or false";
                if (!request.Query.TryGetValue("action", out Action)) return "provide a Studio action";
                string allowed = Action switch
                {
                    "undo" or "redo" or "undoDecal" or "redoDecal" => "stamp",
                    "decal" => "decal x z rotation scale makerSettings",
                    "polygon" => "paint points strength softness",
                    "erase" or "stroke" => "paint points strength softness size angle shape",
                    "road" => "paint roads part strength",
                    "eraseRoad" => "roads part",
                    _ => null,
                };
                if (allowed == null) return "unknown Studio action";
                foreach (string key in request.Query.Keys)
                    if (key != "action" && key != "dryRun" && !allowed.Split(' ').Contains(key))
                        return $"unexpected parameter '{key}' for {Action}";
                if (Action is "undo" or "redo" or "undoDecal" or "redoDecal")
                {
                    if (!request.Query.TryGetValue("stamp", out string raw)
                        || !long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out Stamp) || Stamp <= 0)
                        return "provide the matching current history stamp from Studio status";
                    return null;
                }
                if (Action == "decal")
                {
                    if (!request.Query.TryGetValue("decal", out Material) || string.IsNullOrWhiteSpace(Material))
                        return "provide an exact decal ID";
                    if (request.Query.TryGetValue("makerSettings", out MakerSettings) &&
                        !Material.StartsWith("maker:", StringComparison.Ordinal))
                        return "makerSettings requires a Decal Maker ID";
                    if (!Coordinate(request, "x", out float x) || !Coordinate(request, "z", out float z))
                        return "provide finite map coordinates x,z";
                    Points = new[] { new float2(x, z) };
                    if (!Number(request, "rotation", ref Angle, -float.MaxValue, float.MaxValue)
                        || !Number(request, "scale", ref Scale, 0.05f, 20f))
                        return "provide finite rotation in degrees and scale between 0.05 and 20";
                    return null;
                }
                bool roads = Action == "road" || Action == "eraseRoad";
                if (Action != "eraseRoad" && (!request.Query.TryGetValue("paint", out Material)
                    || string.IsNullOrWhiteSpace(Material))) return "provide an exact paint ID";
                if (!Number(request, "strength", ref Strength, 0.01f, 1f)) return "strength must be in [0.01,1]";
                if (roads)
                {
                    if (request.Query.TryGetValue("part", out string part)) Part = part;
                    if (Part != "roadway" && Part != "sidewalks") return "part must be roadway or sidewalks";
                    if (!request.Query.TryGetValue("roads", out string raw)) return "provide explicit road IDs";
                    foreach (string token in raw.Split(','))
                    {
                        if (Roads.Count >= 32 || !TryParseEntityRef(token, out Entity id)
                            || id.Index <= 0 || id.Version <= 0 || Roads.Contains(id))
                            return "select 1 to 32 unique roads as comma-separated index:version pairs";
                        Roads.Add(id);
                    }
                    return null;
                }
                if (!Number(request, "softness", ref Softness, 0f, 1f)) return "softness must be in [0,1]";
                if (!request.Query.TryGetValue("points", out string points)) return "provide x,z points separated by semicolons";
                if (Action == "polygon")
                {
                    string error = SurfacePolygon.Parse(points, 0.01f, out var ring);
                    if (error != null) return error;
                    Points = ring.Select(p => new float2(p.X, p.Z)).ToArray();
                    double twiceArea = 0;
                    for (int i = 0; i < Points.Length; i++)
                    {
                        float2 a = Points[i], b = Points[(i + 1) % Points.Length];
                        twiceArea += (double)a.x * b.y - (double)a.y * b.x;
                    }
                    if (twiceArea < 0) Array.Reverse(Points);
                }
                else
                {
                    if (!Number(request, "size", ref Size, 1f, 100f)
                        || !Number(request, "angle", ref Angle, -float.MaxValue, float.MaxValue))
                        return "provide size in [1,100] meters and a finite brush angle";
                    if (request.Query.TryGetValue("shape", out string shape)) Shape = shape;
                    if (Shape != "round" && Shape != "square" && Shape != "noise" && Shape != "splatter" && Shape != "streaks")
                        return "unknown brush shape";
                    string[] pairs = points.Split(';');
                    if (pairs.Length > 64) return "a stroke can have up to 64 points";
                    Points = new float2[pairs.Length];
                    for (int i = 0; i < pairs.Length; i++)
                    {
                        string[] pair = pairs[i].Split(',');
                        if (pair.Length != 2 || !float.TryParse(pair[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                            || !float.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)
                            || !math.isfinite(x) || !math.isfinite(z) || math.abs(x) > kWorldHalfSize || math.abs(z) > kWorldHalfSize)
                            return $"invalid stroke point {i}";
                        Points[i] = new float2(x, z);
                    }
                }
                // Bound native raster work before creating the stroke (down to 6.25 cm texels).
                float2 min = Points[0], max = Points[0];
                foreach (var p in Points) { min = math.min(min, p); max = math.max(max, p); }
                if (math.any(max - min > 512f)) return "split ground painting into spans of at most 512 m";
                return null;
            }
        }

        private const BindingFlags StudioInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static T StudioProperty<T>(object value, string name) =>
            (T)value.GetType().GetProperty(name, StudioInstance).GetValue(value);

        private sealed class StudioItem
        {
            public string category, id, name, nameKey, kind;
        }

        private static List<StudioItem> StudioMaterials(object library)
        {
            var items = new List<StudioItem>();
            void Add(string group, string category)
            {
                foreach (object item in StudioProperty<IEnumerable>(library, group))
                {
                    Type type = item.GetType();
                    items.Add(new StudioItem
                    {
                        category = category,
                        id = (string)type.GetField("Id").GetValue(item),
                        name = (string)type.GetField("Name").GetValue(item),
                        nameKey = (string)type.GetField("NameKey").GetValue(item),
                        kind = category == "decal" ? "decal" : (string)type.GetField("Kind").GetValue(item),
                    });
                }
            }
            Add("Paints", "paint");
            Add("Blends", "blend");
            Add("Decals", "decal");
            return items;
        }


        private const string Maker = "Placemaker.Game.Decals.Maker.";
        private object m_MakerStep;
        private int m_MakerVersion;
        private bool m_MakerUndone;

        // Decal Maker v2 has its own catalog and history. Picture inputs
        // are validated separately from the procedural kind names.
        internal static bool ProceduralKind(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            string[] pair = key.Split('/');
            if (pair.Length != 2 || pair[1].Length == 0 || !pair[1].All(char.IsLetterOrDigit)) return false;
            return pair[0] is "puddle" or "mud" or "pile" or "plantBits" or "stain" or "cracks"
                or "patch" or "worn" or "tracks" or "smallBits" or "groundPatch" or "crackPlants"
                or "centerpiece" or "markings" or "linesArrows" or "courts";
        }

        private static void AddMakerDecals(Assembly mod, List<StudioItem> items)
        {
            Type maker = mod.GetType("Placemaker.Core.Decals.Maker.DecalMaker");
            object types = mod.GetType(Maker + "MakerTypesHost")?.GetProperty("Types")?.GetValue(null);
            if (types == null || !(maker?.GetProperty("Kinds")?.GetValue(null) is IEnumerable<string> kinds)) return;
            MethodInfo has = types.GetType().GetMethod("Has", new[] { typeof(string) });
            foreach (string key in kinds.Where(k => k == "picture/picture" || ProceduralKind(k)))
            {
                if (!(bool)has.Invoke(types, new object[] { key.Split('/')[0] })) continue;
                items.Add(new StudioItem { category = "decal", id = "maker:" + key, name = key,
                    kind = key == "picture/picture" ? "picture" : "procedural" });
            }
        }

        private static float[] MakerScales(Assembly mod) =>
            (float[])mod.GetType(Maker + "DecalDefs")?.GetField("Steps")?.GetValue(null);

        internal static int MakerStamp(int saved, int current, bool undone, bool redo) =>
            saved > 0 && saved == current && undone == redo ? saved : 0;

        private int MakerStamp(Assembly mod, bool redo)
        {
            if (m_MakerStep == null) return 0;
            var history = mod.GetType(Maker + "DecalUndo", true);
            return MakerStamp(m_MakerVersion, (int)history.GetProperty("Version").GetValue(null), m_MakerUndone, redo);
        }

        private object MakerBatch()
        {
            if (m_MakerStep == null) return null;
            var batches = (IList)m_MakerStep.GetType().GetField("Batches").GetValue(m_MakerStep);
            if (batches.Count != 1) return null;
            object batch = batches[0];
            int Count(string key) => (int)batch.GetType().GetField(key).GetValue(batch);
            return new
            {
                id = Count("Id"), done = StudioProperty<bool>(batch, "Done"),
                made = Count("Made"), failed = Count("Failed"), dropped = Count("Dropped"),
            };
        }

        private BridgeResponse MakerEdit(Assembly mod, StudioCommand command)
        {
            Type placeType = mod.GetType(Maker + "DecalMakerPlaceSystem", true);
            object place = World.GetExistingSystemManaged(placeType);
            Type undo = mod.GetType(Maker + "DecalUndo", true);
            if (place == null || mod.GetType(Maker + "DecalMakerPrefabs", true).GetProperty("Instance").GetValue(null) == null)
                return BridgeResponse.Error(503, "Decal Maker is unavailable");
            int pending = StudioProperty<int>(place, "Queued");
            if (command.Action != "decal")
            {
                bool redo = command.Action == "redoDecal";
                if (command.Stamp != MakerStamp(mod, redo))
                    return BridgeResponse.Error(409, "only the latest bridge decal can be undone or redone, and its stamp must still be current");
                if (!command.DryRun)
                {
                    if (!(bool)undo.GetMethod(redo ? "Redo" : "Undo").Invoke(null, null))
                        return BridgeResponse.Error(409, "Decal Maker could not replay this edit");
                    m_MakerUndone = !redo;
                }
            }
            else
            {
                if (StudioProperty<int>(place, "LiveCount") + pending >= 200000)
                    return BridgeResponse.Error(409, "Decal Maker city limit reached");
                int step = Array.IndexOf(MakerScales(mod), command.Scale);
                if (step < 0) return BridgeResponse.Error(400, "choose a scale from makerScales");
                string key = command.Material.Substring("maker:".Length);
                string issue = PmMakerImageSettings(mod, key, command.MakerSettings, out string settings);
                if (issue != null) return BridgeResponse.Error(400, issue);
                if (!command.DryRun)
                {
                    string[] pair = key.Split('/');
                    Type defs = mod.GetType(Maker + "DecalDefs", true);
                    Type placementType = mod.GetType(Maker + "DecalPlacement", true);
                    Type stepType = mod.GetType(Maker + "DecalUndo+Step", true);
                    var push = undo.GetMethod("Push", new[] { stepType });
                    var create = placeType.GetMethod("Create", new[] { typeof(IList<>).MakeGenericType(placementType) });
                    if (create == null || push == null) return BridgeResponse.Error(503, "incompatible Decal Maker API");
                    object def = defs.GetMethod("Define").Invoke(null, new object[] { pair[0], settings });
                    if (def == null) return BridgeResponse.Error(409, "Decal Maker refused the built-in definition");
                    string id = (string)def.GetType().GetField("Id").GetValue(def);
                    object decalKey = Activator.CreateInstance(mod.GetType(Maker + "DecalKey", true), id, 0, step, false, 0);
                    object item = Activator.CreateInstance(placementType);
                    var p = command.Points[0];
                    // The native placement job uses NaN as the terrain height sentinel.
                    placementType.GetField("Key").SetValue(item, decalKey);
                    placementType.GetField("P").SetValue(item, new float3(p.x, float.NaN, p.y));
                    placementType.GetField("R").SetValue(item, quaternion.RotateY(math.radians(command.Angle % 360f)));

                    object edit = Activator.CreateInstance(stepType, true);
                    stepType.GetField("What").SetValue(edit, "CS2MCP decal");
                    var asked = (IList)stepType.GetField("Asked").GetValue(edit);
                    var batches = (IList)stepType.GetField("Batches").GetValue(edit);
                    asked.Add(item);
                    batches.Add(create.Invoke(place, new object[] { asked }));
                    push.Invoke(null, new[] { edit });
                    m_MakerStep = edit;
                    m_MakerUndone = false;
                }
            }
            if (!command.DryRun) m_MakerVersion = (int)undo.GetProperty("Version").GetValue(null);
            return BridgeResponse.Json(new
            {
                action = command.Action, decal = command.Material, dryRun = command.DryRun,
                valid = true, accepted = !command.DryRun, makerBatch = command.DryRun ? null : MakerBatch(),
                makerUndoStamp = MakerStamp(mod, false), makerRedoStamp = MakerStamp(mod, true),
                note = "Decal Maker placement is asynchronous. Check makerBatch for completion. Its undo history is separate from Studio paint.",
            });
        }

        private static long StudioStamp(object history, bool redo)
        {
            // CanUndo/CanRedo also removes obsolete entries before reading the stamp.
            if (!StudioProperty<bool>(history, redo ? "CanRedo" : "CanUndo")) return 0;
            return StudioProperty<long>(history, redo ? "RedoStamp" : "NewestStamp");
        }

        private BridgeResponse PlacemakerStudio(BridgeRequest request, Assembly mod)
        {
            bool write = request.Path == "/build/placemaker/studio";
            if ((!write && request.Path != "/placemaker/studio") || request.Method != (write ? "POST" : "GET"))
                return BridgeResponse.Error(405, "GET /placemaker/studio or POST /build/placemaker/studio");
            var command = new StudioCommand();
            if (write)
            {
                string error = command.Parse(request);
                if (error != null) return BridgeResponse.Error(400, error);
            }

            Type layerType = mod.GetType("Placemaker.Game.Studio.StudioLayerSystem");
            Type libraryType = mod.GetType("Placemaker.Game.Studio.StudioLibrary");
            var layer = layerType == null ? null : World.GetExistingSystemManaged(layerType);
            object library = libraryType?.GetMethod("Ensure", Type.EmptyTypes)?.Invoke(null, null);
            if (layer == null || !layer.Enabled || library == null || !StudioProperty<bool>(library, "IsLoaded"))
                return BridgeResponse.Error(503, "Placemaker Studio is not ready");
            var items = StudioMaterials(library);
            if (!write || command.Action == "decal") AddMakerDecals(mod, items);
            object history = StudioProperty<object>(layer, "History");
            bool stroking = StudioProperty<bool>(layer, "Stroking");
            bool decoding = StudioProperty<bool>(layer, "Decoding");
            int pending = StudioProperty<int>(layer, "OpsPending");
            bool roadsReading = StudioProperty<bool>(layer, "RoadsReading");
            if (!write)
            {
                string category = request.Query.TryGetValue("category", out string raw) ? raw : "all";
                if (category != "all" && category != "paint" && category != "blend" && category != "decal")
                    return BridgeResponse.Error(400, "category must be paint, blend, decal or all");
                int limit = 50, offset = 0;
                if ((request.Query.ContainsKey("limit") && (!request.TryGetInt("limit", out limit) || limit < 1 || limit > 100))
                    || (request.Query.ContainsKey("offset") && (!request.TryGetInt("offset", out offset) || offset < 0)))
                    return BridgeResponse.Error(400, "limit must be in [1,100] and offset nonnegative");
                request.Query.TryGetValue("query", out string q);
                bool Match(string s) => s != null && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                var found = items.Where(i => (category == "all" || category == i.category)
                    && (string.IsNullOrEmpty(q) || Match(i.id) || Match(i.name) || Match(i.nameKey) || Match(i.kind))).ToList();
                return BridgeResponse.Json(new
                {
                    stroking, decoding, pending, roadsReading,
                    makerScales = MakerScales(mod), makerBatch = MakerBatch(),
                    makerUndoStamp = MakerStamp(mod, false), makerRedoStamp = MakerStamp(mod, true),
                    undoStamp = StudioStamp(history, false), redoStamp = StudioStamp(history, true),
                    undoLabel = StudioProperty<string>(history, "UndoLabel"),
                    redoLabel = StudioProperty<string>(history, "RedoLabel"),
                    matched = found.Count, offset, materials = found.Skip(offset).Take(limit).ToList(),
                });
            }
            if (stroking || decoding || roadsReading || pending > 0)
                return BridgeResponse.Error(409, "Studio is reading or processing a stroke; check status before editing");
            if (command.Material != null && !items.Any(i => i.id == command.Material
                && (command.Action == "decal" ? i.category == "decal"
                    : i.category == "paint" || (i.category == "blend" && command.Action != "road"))))
                return BridgeResponse.Error(400, "unknown or incompatible Studio ID; roads require a plain paint");
            if (command.Action is "undoDecal" or "redoDecal" ||
                (command.Action == "decal" && command.Material.StartsWith("maker:", StringComparison.Ordinal)))
                return MakerEdit(mod, command);
            if (command.Action == "decal")
            {
                var stamp = PmPictureStamp(mod, command);
                if (stamp != null) return stamp;
            }
            return StudioEdit(command, mod, layer, history);
        }

        private BridgeResponse StudioEdit(StudioCommand command, Assembly mod, object layer, object history)
        {
            Type layerType = layer.GetType();
            int version = StudioProperty<int>(history, "Version");
            int? decalId = null;
            int? roadRecordsChanged = null;
            Dictionary<string, string> roadPaint = null;
            bool accepted = false;
            switch (command.Action)
            {
                case "undo":
                case "redo":
                    bool redo = command.Action == "redo";
                    if (StudioStamp(history, redo) != command.Stamp)
                        return BridgeResponse.Error(409, "Studio history has changed; inspect the current stamp first");
                    if (!command.DryRun)
                        accepted = (bool)history.GetType().GetMethod(redo ? "Redo" : "Undo", Type.EmptyTypes).Invoke(history, null);
                    break;

                case "decal":
                    Type placeType = mod.GetType("Placemaker.Game.Studio.Place.StudioPlaceSystem");
                    var place = placeType == null ? null : World.GetExistingSystemManaged(placeType);
                    if (place == null || !StudioProperty<bool>(place, "Playing") || StudioProperty<int>(place, "JobsPending") > 0)
                        return BridgeResponse.Error(409, "Studio decal placement is not ready");
                    Type stepType = mod.GetType("Placemaker.Game.Studio.Place.PlaceUndo+Step", true);
                    var add = placeType.GetMethod("AddDecal", StudioInstance, null, new[]
                    {
                        typeof(string), typeof(float2), typeof(float), typeof(float), typeof(uint), stepType,
                    }, null);
                    var push = placeType.GetMethod("Push", StudioInstance, null, new[] { stepType }, null);
                    if (add == null || push == null) return BridgeResponse.Error(503, "Studio decal API unavailable");
                    if (!command.DryRun)
                    {
                        object step = Activator.CreateInstance(stepType, true);
                        stepType.GetField("What").SetValue(step, "stamp");
                        var placed = add.Invoke(place, new object[]
                        {
                            command.Material, command.Points[0], math.radians(command.Angle % 360f), command.Scale, 1u, step,
                        });
                        if (placed == null) return BridgeResponse.Error(409, "Placemaker refused the decal; check loading and decal capacity");
                        push.Invoke(place, new[] { step });
                        decalId = (int)placed.GetType().GetField("Id").GetValue(placed);
                        accepted = true;
                    }
                    break;

                case "road":
                case "eraseRoad":
                    Type partType = mod.GetType("Placemaker.Core.Studio.Layer.RoadPart", true);
                    object part = Enum.Parse(partType, command.Part, true);
                    roadPaint = new Dictionary<string, string>();
                    foreach (Entity edge in command.Roads)
                    {
                        if (!EntityManager.Exists(edge) || !EntityManager.HasComponent<Edge>(edge)
                            || !EntityManager.HasComponent<Road>(edge) || EntityManager.HasComponent<Deleted>(edge)
                            || EntityManager.HasComponent<Temp>(edge) || EntityManager.HasComponent<Owner>(edge))
                            return BridgeResponse.Error(409, $"road {edge.Index}:{edge.Version} is stale or belongs to an asset");
                        object[] args = { edge, null };
                        object shape = layerType.GetMethod("RoadShape").Invoke(layer, args);
                        if (shape == null || !(bool)shape.GetType().GetMethod("Has").Invoke(shape, new[] { part }))
                            return BridgeResponse.Error(409, $"road {edge.Index}:{edge.Version}: {args[1] ?? "part unavailable"}");
                        roadPaint[$"{edge.Index}:{edge.Version}"] = (string)layerType.GetMethod("RoadPaintOn")
                            .Invoke(layer, new[] { (object)edge, part });
                    }
                    // Placemaker extends road painting through degree-two nodes. Do
                    // not change additional segments the caller has not selected.
                    var expanded = (List<Entity>)layerType.GetMethod("RoadTargets")
                        .Invoke(layer, new object[] { command.Roads, part });
                    var additional = expanded.Where(e => EntityManager.HasComponent<Edge>(e)
                        && !command.Roads.Contains(e)).Select(e => $"{e.Index}:{e.Version}").ToList();
                    if (additional.Count != 0)
                    {
                        if (!command.DryRun)
                            return BridgeResponse.Error(409, "road run extends outside selected IDs; preview the full run with dryRun=true");
                        return BridgeResponse.Json(new
                        {
                            dryRun = true, valid = false, additionalCount = additional.Count,
                            additionalRoads = additional.Take(32).ToList(),
                            note = "Placemaker includes connecting segments. Select the whole run to apply.",
                        });
                    }
                    if (!command.DryRun)
                    {
                        bool erase = command.Action == "eraseRoad";
                        if (erase && roadPaint.Values.All(string.IsNullOrEmpty))
                            return BridgeResponse.Error(409, "no Studio road material to erase on the selected segments");
                        string label = (erase ? "Clear " : "Paint ") + command.Part;
                        roadRecordsChanged = (int)layerType.GetMethod("RoadsPaint").Invoke(layer, new object[]
                        {
                            command.Roads, part, erase ? null : command.Material, label, command.Strength,
                        });
                        accepted = roadRecordsChanged > 0;
                    }
                    break;

                case "polygon":
                case "stroke":
                case "erase":
                    if (!command.DryRun) accepted = PaintStudioGround(command, mod, layer, history, version);
                    break;
            }
            if (!command.DryRun && !accepted) return BridgeResponse.Error(409, "Studio did not accept the requested operation");
            return BridgeResponse.Json(new
            {
                action = command.Action, dryRun = command.DryRun, valid = true, accepted, decalId, roadRecordsChanged,
                previousRoadPaint = roadPaint,
                undoStamp = StudioStamp(history, false), redoStamp = StudioStamp(history, true),
                note = command.DryRun ? "Inputs checked only. No edit submitted."
                    : "Studio accepted the operation. Rendering is asynchronous. Check status before editing again.",
            });
        }

        private static bool PaintStudioGround(StudioCommand command, Assembly mod, object layer, object history, int version)
        {
            // Isolate ground edits from road materials and restore the player's brush settings.
            Type type = layer.GetType();
            var roads = type.GetProperty("StrokeOnRoads");
            var walks = type.GetProperty("StrokeOnWalks");
            object prevRoads = roads.GetValue(layer), prevWalks = walks.GetValue(layer);
            try
            {
                roads.SetValue(layer, false);
                walks.SetValue(layer, false);
                if (command.Action == "polygon")
                {
                    Type polygonType = mod.GetType("Placemaker.Core.Studio.Layer.StrokeShape", true);
                    object polygon = Activator.CreateInstance(polygonType);
                    polygonType.GetField("Rings").SetValue(polygon, new[] { command.Points });
                    polygonType.GetField("Strength").SetValue(polygon, command.Strength);
                    polygonType.GetField("Focus").SetValue(polygon, command.Points[0]);
                    object fade = polygonType.GetMethod("FadeFor").Invoke(null, new object[] { command.Softness });
                    polygonType.GetField("Fade").SetValue(polygon, fade);
                    return (bool)type.GetMethod("ShapeStroke").Invoke(layer, new[] { command.Material, (object)false, polygon });
                }
                Type brush = mod.GetType("Placemaker.Core.Studio.Layer.BrushShapeKind", true);
                object shape = Enum.Parse(brush, command.Shape, true);
                // The erase flag targets one material. Never set eraseAll.
                type.GetMethod("StrokeLine").Invoke(layer, new object[]
                {
                    command.Material, command.Action == "erase", false, command.Points, command.Size,
                    command.Strength, command.Softness, shape, command.Angle % 360f,
                });
                return StudioProperty<int>(history, "Version") != version;
            }
            finally
            {
                roads.SetValue(layer, prevRoads);
                walks.SetValue(layer, prevWalks);
            }
        }
    }
}
