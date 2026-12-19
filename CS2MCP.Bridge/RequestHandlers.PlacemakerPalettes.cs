using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private static JObject PmPaletteCatalog(Type store) =>
            JObject.Parse((string)PmProjectApi.Call(store, "Json"));

        private static JObject PmPaletteFind(JObject catalog, string id) =>
            catalog["palettes"].OfType<JObject>().FirstOrDefault(p => (string)p["id"] == id);

        // Use data only, never paths or the IDs of a destination palette.
        internal static string PmPaletteValidate(JObject entry, JObject catalog)
        {
            bool Text(JToken t) => t?.Type == JTokenType.String && ((string)t).Length <= 80 &&
                !((string)t).Any(c => char.IsControl(c) || c == '<' || c == '>');
            if (entry == null || !(entry["houses"] is JArray houses) || houses.Count == 0 || houses.Count > 40)
                return "a palette needs 1..40 houses";
            if (entry.Properties().Any(p => !new[] { "houses", "type", "yard", "look", "ground" }.Contains(p.Name)))
                return "unsupported palette field";
            foreach (string key in new[] { "type", "look", "yard" })
            {
                if (entry[key] == null || (Text(entry[key]) && (string)entry[key] == "")) continue;
                if (!Text(entry[key]) || !(key == "yard" ? catalog["yards"].Any(y => (string)y["id"] == (string)entry[key])
                    : catalog["palettes"].Any(p => (string)p[key] == (string)entry[key])))
                    return "unsupported house " + key;
            }
            if (entry["ground"] != null && (!(entry["ground"] is JObject ground) || ground.Properties().Any(p =>
                !catalog["groundParts"].Values<string>().Contains(p.Name) || !Text(p.Value)
                || !catalog["groundPaints"].Values<string>().Contains((string)p.Value))))
                return "ground must use a known part and an available house ground paint";
            foreach (JToken token in houses)
            {
                if (!(token is JObject house) || !Text(house["style"]) ||
                    !catalog["styles"].Values<string>().Contains((string)house["style"])) return "unknown house style";
                bool Floor(JToken n) => n == null || (n.Type == JTokenType.Integer &&
                    int.TryParse(n.ToString(), out int value) && value >= 1 && value <= 4);
                if (!Floor(house["floorsMin"]) || !Floor(house["floorsMax"]) ||
                    ((int?)house["floorsMin"] ?? 1) > ((int?)house["floorsMax"] ?? 2))
                    return "invalid floor range";
                foreach (var prop in house.Properties())
                {
                    if (prop.Name == "style" || prop.Name == "floorsMin" || prop.Name == "floorsMax") continue;
                    if (prop.Name == "allow")
                    {
                        if (!(prop.Value is JObject parts)) return "expected house part choices";
                        foreach (var part in parts.Properties())
                            if (!(catalog["choices"][part.Name] is JArray allowed) || !(part.Value is JArray values)
                                || values.Count == 0 || values.Any(t => !Text(t) || !allowed.Values<string>().Contains((string)t)))
                                return "unsupported choice for " + part.Name;
                        continue;
                    }
                    if (!new[] { "walls", "trims", "roofs", "doors", "garages", "accents" }.Contains(prop.Name)
                        || !(prop.Value is JArray colors) || colors.Count > 24
                        || colors.Any(t => !Text(t) || ((string)t).Length != 7 || ((string)t)[0] != '#'
                            || !((string)t).Skip(1).All(Uri.IsHexDigit))) return "expected #rrggbb colors for a house part";
                }
            }
            return null;
        }

        private static BridgeResponse PlacemakerPalette(BridgeRequest request, Assembly mod)
        {
            Type store = PmProjectApi.TypeOf(mod, "Game.Buildings.HousePaletteStore");
            JObject catalog = PmPaletteCatalog(store);
            // HousePaletteStore lists only the player's custom paints under
            // ownPaints. Shipped palettes also reference built-in Studio paints.
            object library = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Game.Studio.StudioLibrary"), "Ensure");
            if (library == null || !(bool)PmProjectApi.Read(library, "IsLoaded"))
                return BridgeResponse.Error(503, "Studio paints are loading");
            catalog["groundPaints"] = new JArray(PmProjectApi.Items(library, "Paints")
                .Where(p => PmProjectApi.Text(p, "Kind") != "tint").Select(p => PmProjectApi.Text(p, "Id"))
                // Some native parts use special materials such as pool water
                // that do not appear in the regular paint picker.
                .Concat(catalog["palettes"].OfType<JObject>().Where(p => (bool)p["builtIn"])
                    .SelectMany(p => p["ground"].Children<JProperty>().Select(entry => (string)entry.Value))).Distinct());
            var palettes = catalog["palettes"].OfType<JObject>().ToList();
            // Native style-specific parts (e.g. mission gables) are serialized
            // in the stock palettes, outside the common HouseChoices list.
            var choices = (JObject)catalog["choices"];
            foreach (var p in palettes.Where(p => (bool)p["builtIn"]))
                foreach (var house in p["houses"].OfType<JObject>())
                    foreach (var part in house["allow"].Children<JProperty>())
                    {
                        if (!(choices[part.Name] is JArray allowed))
                            choices[part.Name] = allowed = new JArray();
                        foreach (string value in part.Value.Values<string>())
                            if (!allowed.Values<string>().Contains(value)) allowed.Add(value);
                    }
            var receipts = PmDesignReceipts();
            bool Owned(JObject p) => p != null && !(bool)p["builtIn"]
                && receipts.TryGetValue("palette:" + (string)p["id"], out var saved) && saved == p.ToString(Formatting.None);
            if (request.Path == "/placemaker/palettes")
            {
                if (request.Query.TryGetValue("id", out string id))
                {
                    JObject match = PmPaletteFind(catalog, id);
                    if (match == null) return BridgeResponse.Error(404, "unknown house palette");
                    JObject definition = (JObject)match.DeepClone();
                    foreach (var key in new[] { "builtIn", "name", "id" }) definition.Remove(key);
                    return BridgeResponse.Json(new { id, name = (string)match["name"], definition, canCleanUp = Owned(match) });
                }
                foreach (var paint in catalog["ownPaints"].OfType<JObject>()) paint.Remove("pic");
                catalog["palettes"] = new JArray(palettes.Select(p => new JObject
                {
                    ["id"] = p["id"], ["name"] = p["name"], ["type"] = p["type"],
                    ["builtIn"] = p["builtIn"], ["houses"] = p["houses"].Count()
                }));
                return BridgeResponse.Json(catalog);
            }
            if (request.Method != "POST") return BridgeResponse.Error(405, "palette edits require POST");
            JObject args;
            try
            {
                args = JObject.Parse(request.Body ?? "", new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            }
            catch (JsonException) { return BridgeResponse.Error(400, "expected a palette object"); }
            if (args.Properties().Any(p => p.Name == "dryRun" ? p.Value.Type != JTokenType.Boolean :
                p.Name == "definition" ? p.Value.Type != JTokenType.Object :
                !new[] { "name", "id", "action" }.Contains(p.Name) || p.Value.Type != JTokenType.String))
                return BridgeResponse.Error(400, "invalid palette options");
            bool dryRun = (bool?)args["dryRun"] ?? true;
            string action = args.Value<string>("action");
            string source = args.Value<string>("id");
            JObject original = PmPaletteFind(catalog, source);
            if (action == "cleanup")
            {
                if (args["name"] != null || args["definition"] != null) return BridgeResponse.Error(400, "cleanup requires only the palette ID");
                if (!Owned(original)) return BridgeResponse.Error(409, "only unchanged palettes created by this bridge session can be removed");
                if (!dryRun)
                {
                    if (!(bool)PmProjectApi.Call(store, "Delete", source) || PmPaletteFind(PmPaletteCatalog(store), source) != null)
                        return BridgeResponse.Error(409, "Placemaker did not remove the palette");
                    receipts.Remove("palette:" + source);
                }
                return BridgeResponse.Json(new { dryRun, id = source, removed = !dryRun });
            }
            string name = args.Value<string>("name")?.Trim();
            if (action != "copy" && action != "import") return BridgeResponse.Error(400, "choose copy, import or cleanup");
            if (string.IsNullOrWhiteSpace(name) || name.Length > 40 || name.Any(c => char.IsControl(c) || c == '<' || c == '>')
                || palettes.Any(p => string.Equals((string)p["name"], name, StringComparison.OrdinalIgnoreCase)))
                return BridgeResponse.Error(400, "provide a unique palette name up to 40 characters");
            var def = args["definition"] as JObject;
            if (action == "copy" && (original == null || args["definition"] != null)) return BridgeResponse.Error(400, "copy needs an existing palette ID");
            if (action == "import")
            {
                if (source != null) return BridgeResponse.Error(400, "import does not replace existing IDs");
                string err = PmPaletteValidate(def, catalog);
                if (err != null) return BridgeResponse.Error(400, err);
                source = (string)palettes.First(p => (bool)p["builtIn"])["id"];
            }
            if (dryRun) return BridgeResponse.Json(new { dryRun, name, valid = true });
            string created = (string)PmProjectApi.Call(store, "Copy", source, name);
            if (string.IsNullOrEmpty(created) || PmPaletteFind(catalog, created) != null)
                return BridgeResponse.Error(500, "could not confirm new palette ID");
            if (action == "import")
            {
                def["name"] = name;
                def["id"] = created;
                if (!(bool)PmProjectApi.Call(store, "Change", def.ToString(Formatting.None)))
                {
                    PmProjectApi.Call(store, "Delete", created);
                    return BridgeResponse.Error(409, "Placemaker rejected the palette");
                }
            }
            var result = PmPaletteFind(PmPaletteCatalog(store), created);
            if (result == null || (string)result["name"] != name) return BridgeResponse.Error(500, "could not confirm palette creation");
            receipts["palette:" + created] = result.ToString(Formatting.None);
            return BridgeResponse.Json(new { dryRun, id = created, name, houses = result["houses"].Count() });
        }
    }
}
