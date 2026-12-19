using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private static string PmMakerImageSettings(Assembly mod, string key, string raw, out string settings)
        {
            settings = null;
            var maker = mod.GetType("Placemaker.Core.Decals.Maker.DecalMaker");
            if (!(maker?.GetProperty("Kinds")?.GetValue(null) is IEnumerable<string> kinds)
                || !kinds.Contains(key, StringComparer.Ordinal))
                return "unknown Decal Maker kind";
            var doc = mod.GetType(Maker + "MakerTypesHost")?.GetProperty("Doc")?.GetValue(null) as JObject;
            return MakerPictureInput(doc, key, raw, file => PmImageAvailable(mod, file), out settings);
        }

        // Decal Maker's Cut out action stores up to 32 normalized click positions,
        // each optionally followed by tolerance and softness in percent.
        private static string PmPictureCuts(JToken value)
        {
            if (value.Type != JTokenType.String) return null;
            string text = (string)value;
            if (text.Length == 0) return "";
            if (text.Length > 2048) return null;
            string[] picks = text.Split(';');
            if (picks.Length > 32) return null;
            var culture = CultureInfo.InvariantCulture;
            for (int i = 0; i < picks.Length; i++)
            {
                string[] parts = picks[i].Split(',');
                if (parts.Length != 2 && parts.Length != 4) return null;
                for (int j = 0; j < parts.Length; j++)
                {
                    if (!double.TryParse(parts[j], NumberStyles.Float, culture, out double n)
                        || !(n >= 0 && n <= (j < 2 ? 1 : 100))) return null;
                    parts[j] = n.ToString("0.###", culture);
                }
                picks[i] = string.Join(",", parts);
            }
            return string.Join(";", picks);
        }

        // Mirror DecalsPanel.SettingsOf. Only controls declared for the selected
        // native type can contribute values. Paths, editor actions and arbitrary
        // settings payloads never enter the generated DecalDefs definition.
        internal static string MakerPictureInput(JObject doc, string key, string raw, Func<string, bool> available,
            out string settings)
        {
            settings = null;
            bool picture = key == "picture/picture", kaleido = key == "centerpiece/kaleidoscope";
            if (!picture && !ProceduralKind(key)) return "unsupported Decal Maker kind";
            string[] pair = key.Split('/');
            if (raw == null)
            {
                if (picture) return "picture decals require makerSettings.image";
                settings = JsonConvert.SerializeObject(new { kind = pair[1], seed = 1 });
                return null;
            }
            JObject input;
            try { input = MaterialInput.Parse(raw); }
            catch (JsonException) { return "makerSettings requires one JSON object with unique keys"; }
            if (input == null) return "invalid makerSettings";
            var type = doc?["groups"]?.Children<JObject>().SelectMany(group => group["types"].Children<JObject>())
                .FirstOrDefault(t => (string)t["id"] == pair[0]);
            if (type == null) return "Decal Maker type metadata is unavailable";
            if (!picture && !kaleido && (bool?)type["outlined"] != true)
                return "this decal kind does not accept an image mask";
            string imageKey = picture ? "image" : kaleido ? "kaleidoImage" : "maskPicture";
            if (input[imageKey]?.Type != JTokenType.String) return "provide a Studio picture ID in " + imageKey;
            string selector = kaleido ? "pattern" : "shape";
            if (!picture)
            {
                if (input[selector] != null && !JToken.DeepEquals(input[selector], new JValue("picture")))
                    return selector + " must be picture";
                input[selector] = "picture";
            }

            var controls = new Dictionary<string, JObject>(StringComparer.Ordinal);
            void Add(JToken list)
            {
                if (list is JArray array)
                    foreach (JObject item in array.OfType<JObject>())
                        if (item["id"]?.Type == JTokenType.String) controls[(string)item["id"]] = item;
            }
            if (type["sets"] is JArray sets)
                foreach (string set in sets.Values<string>()) Add(doc["sets"]?[set]?["settings"]);
            Add(type["settings"]);
            Add(doc["shared"]?["color"]);
            if ((bool?)type["outlined"] == true) Add(doc["shape"]);
            Add(doc["shared"]?["finish"]);
            if (!controls.TryGetValue(imageKey, out var image) || (string)image["widget"] != "image"
                || image["action"] != null || !MaterialInput.Control(image, input[imageKey], available))
                return "choose an available image ID from the Studio library";

            int seed = 1;
            var output = new JObject { ["kind"] = pair[1] };
            foreach (var field in input.Properties())
            {
                string id = field.Name;
                JToken value = field.Value;
                if (id == "seed")
                {
                    if (value.Type != JTokenType.Integer || !MaterialInput.Numeric(value, int.MinValue, int.MaxValue, true))
                        return "seed must be a signed 32-bit integer";
                    seed = (int)value;
                    continue;
                }
                if (id == "kind" || !controls.TryGetValue(id, out var control))
                    return "unknown or reserved Decal Maker control";
                if (id == imageKey)
                {
                    output[id] = (string)value;
                    continue;
                }
                if (id == "cutPicks" && picture && (string)control["widget"] == "image")
                {
                    string cuts = PmPictureCuts(value);
                    if (cuts == null) return "cutPicks expects up to 32 x,y or x,y,tolerance,softness tuples separated by semicolons";
                    output[id] = cuts;
                    continue;
                }
                if (control["action"] != null || (string)control["widget"] == "image"
                    || !MaterialInput.Control(control, value))
                    return $"invalid Decal Maker control '{id}'";
                if (control["only"]?["kind"] is JArray kinds && !kinds.Values<string>().Contains(pair[1]))
                    return $"control '{id}' does not apply to this kind";
                if (control["step"] != null && control["min"] != null && (double)control["step"] > 0
                    && (value.Type == JTokenType.Float || value.Type == JTokenType.Integer))
                {
                    double steps = ((double)value - (double)control["min"]) / (double)control["step"];
                    if (Math.Abs(steps - Math.Round(steps)) > 1e-6) return $"invalid step for '{id}'";
                }
                output[id] = value.DeepClone();
            }
            // Match the native settings order for stable DecalDefs keys.
            var canonical = new JObject(output.Properties().OrderBy(p => p.Name, StringComparer.Ordinal));
            canonical["seed"] = seed;
            settings = canonical.ToString(Formatting.None);
            return null;
        }
    }
}
