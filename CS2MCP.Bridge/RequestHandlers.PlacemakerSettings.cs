using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Game.Settings;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Settings buttons are write-only bool properties, some of which delete
        // data. Never look up a member or invoke a callback by a client's name.
        internal sealed class PmSettingsPanel
        {
            private readonly object m_Settings;
            private readonly Dictionary<string, PropertyInfo> m_Options = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
            private readonly List<PropertyInfo> m_Keys = new List<PropertyInfo>();

            public PmSettingsPanel(object settings)
            {
                m_Settings = settings;
                foreach (var p in settings.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    var section = p.GetCustomAttribute<SettingsUISectionAttribute>();
                    if (section == null || p.GetMethod?.IsPublic != true || p.SetMethod?.IsPublic != true ||
                        p.GetIndexParameters().Length != 0 || p.IsDefined(typeof(SettingsUIHiddenAttribute)) ||
                        p.IsDefined(typeof(SettingsUIButtonAttribute))) continue;
                    if (section.tab == "Keys" && p.IsDefined(typeof(SettingsUIKeyboardBindingAttribute)))
                        m_Keys.Add(p);
                    if (section.tab != "Main" && section.tab != "Building" && section.tab != "AreaTools") continue;
                    if (p.PropertyType == typeof(bool) || p.PropertyType.IsEnum ||
                        ((p.PropertyType == typeof(int) || p.PropertyType == typeof(float))
                            && p.GetCustomAttribute<SettingsUISliderAttribute>() != null))
                        m_Options.Add(p.Name, p);
                }
            }

            internal JObject Snapshot()
            {
                var result = new JObject();
                foreach (var p in m_Options.Values)
                {
                    object value = p.GetValue(m_Settings);
                    result[p.Name] = p.PropertyType.IsEnum ? new JValue(value.ToString()) : JToken.FromObject(value);
                }
                return result;
            }

            private static string Disabled(string id, JObject values)
            {
                bool On(string name) => (bool?)values[name] == true;
                return id switch
                {
                    "BrushStopAllZoned" when !On("BrushStopZoned") => "enable BrushStopZoned first",
                    "BlockPaintAvoidEmptyZones" when !On("BrushStopZoned") || !On("BrushStopAllZoned")
                        => "enable BrushStopZoned and BrushStopAllZoned first",
                    "BrushSnapDistance" or "BrushSmoothing" when On("BrushPaintOverAnything") => "disable BrushPaintOverAnything first",
                    "ChargeNetConstruction" or "ServiceFees" when On("FreeMode") => "disable FreeMode first",
                    "DefaultParkingFee" when !On("ParkingEconomy") => "enable ParkingEconomy first",
                    _ => null,
                };
            }

            internal object[] Keys() => m_Keys.Select(p =>
            {
                var binding = p.GetValue(m_Settings);
                var defaults = p.GetCustomAttribute<SettingsUIKeyboardBindingAttribute>();
                return (object)new
                {
                    name = p.Name, section = "Keys", readOnly = true,
                    key = PmProjectApi.Text(binding, "path"),
                    modifiers = PmProjectApi.Items(binding, "modifiers").Select(m => PmProjectApi.Text(m, "m_Path")).ToArray(),
                    defaultKey = defaults.control, ctrl = defaults.ctrl, alt = defaults.alt, shift = defaults.shift
                };
            }).ToArray();

            public BridgeResponse List(string name, string section)
            {
                var values = Snapshot();
                var options = new List<object>();
                foreach (var p in m_Options.Values)
                {
                    var location = p.GetCustomAttribute<SettingsUISectionAttribute>();
                    if ((section != null && section != location.tab) || (name != null && name != p.Name)) continue;
                    var slider = p.GetCustomAttribute<SettingsUISliderAttribute>();
                    string reason = Disabled(p.Name, values);
                    options.Add(new
                    {
                        name = p.Name, section = location.tab, group = location.simpleGroup,
                        kind = p.PropertyType.IsEnum ? "choice" : slider == null ? "boolean" : "number",
                        value = values[p.Name], enabled = reason == null, disabledReason = reason,
                        choices = p.PropertyType.IsEnum ? Enum.GetNames(p.PropertyType) : null,
                        min = slider?.min, max = slider?.max, step = slider?.step, unit = slider?.unit
                    });
                }
                object[] keys = section == null || section == "Keys" ? Keys() : Array.Empty<object>();
                if (name != null) keys = keys.Where(k => PmProjectApi.Text(k, "name") == name).ToArray();
                if (options.Count == 0 && keys.Length == 0) return BridgeResponse.Error(404, "unknown Placemaker setting or section");
                return BridgeResponse.Json(new { scope = "global", count = options.Count, options, keys });
            }

            private static object ConvertValue(PropertyInfo p, JToken token)
            {
                if (p.PropertyType == typeof(bool))
                    return token.Type == JTokenType.Boolean ? (object)(bool)token : null;
                if (p.PropertyType.IsEnum)
                {
                    if (token.Type != JTokenType.String || !Enum.GetNames(p.PropertyType).Contains((string)token)) return null;
                    return Enum.Parse(p.PropertyType, (string)token);
                }
                var slider = p.GetCustomAttribute<SettingsUISliderAttribute>();
                if (token.Type != JTokenType.Float && token.Type != JTokenType.Integer) return null;
                if (!double.TryParse(token.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                    || !(n >= slider.min && n <= slider.max) || slider.step <= 0) return null;
                double step = (n - slider.min) / slider.step;
                if (Math.Abs(Math.Round(step) - step) > 0.00001) return null;
                if (p.PropertyType == typeof(int)) return n == Math.Truncate(n) ? (object)(int)n : null;
                return (float)n;
            }

            internal bool CanRestore(JObject options)
            {
                var properties = m_Settings.GetType().GetProperties(BindingFlags.Instance | BindingFlags.DeclaredOnly | BindingFlags.Public);
                foreach (var field in options.Properties())
                {
                    var p = properties.FirstOrDefault(item => item.Name == field.Name);
                    if (p?.GetMethod?.IsPublic != true || p.SetMethod?.IsPublic != true || p.GetIndexParameters().Length != 0 ||
                        p.IsDefined(typeof(SettingsUIButtonAttribute)) || p.Name.StartsWith("Debug", StringComparison.Ordinal) ||
                        p.Name == "TestPopup" || p.Name == "ImportFile" || p.Name == "PolishNewHouses") return false;
                    var token = field.Value;
                    if (p.PropertyType == typeof(string))
                    {
                        if (token.Type != JTokenType.Null && (token.Type != JTokenType.String || ((string)token).Length > 65536)) return false;
                    }
                    else if (p.PropertyType == typeof(bool) || p.PropertyType.IsEnum || p.IsDefined(typeof(SettingsUISliderAttribute)))
                    {
                        if (ConvertValue(p, token) == null) return false;
                    }
                    else if (p.PropertyType == typeof(int))
                    {
                        if (token.Type != JTokenType.Integer || !int.TryParse(token.ToString(), out _)) return false;
                    }
                    else if (p.PropertyType != typeof(float) || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                        || !(Math.Abs((double)token) <= 1000000)) return false;
                }
                return m_Options.Keys.All(key => options[key] != null) && Change(
                    new JObject(options.Properties().Where(p => m_Options.ContainsKey(p.Name))), true, true, null).Status == 200;
            }

            // Validate the complete batch before touching the live object. The
            // native Apply() also clears subordinate zone flags in this order.
            internal BridgeResponse Change(JObject updates, bool import, bool dryRun, Action apply)
            {
                if (updates == null || updates.Count == 0) return BridgeResponse.Error(400, "empty settings change");
                JObject before = Snapshot(), after = (JObject)before.DeepClone();
                foreach (var field in updates.Properties())
                {
                    if (!m_Options.TryGetValue(field.Name, out var p)) return BridgeResponse.Error(400, "unsupported Placemaker setting " + field.Name);
                    object value = ConvertValue(p, field.Value);
                    if (value == null) return BridgeResponse.Error(400, "invalid value for " + field.Name + ". Check its choices or slider range and step");
                    after[field.Name] = p.PropertyType.IsEnum ? new JValue(value.ToString()) : JToken.FromObject(value);
                }
                foreach (string key in new[] { "BrushStopAllZoned", "BlockPaintAvoidEmptyZones" })
                {
                    if (after[key] == null || Disabled(key, after) == null) continue;
                    if ((bool?)updates[key] == true) return BridgeResponse.Error(400, key + " conflicts with the selected zoning rules");
                    after[key] = false;
                }
                var changes = new JObject();
                foreach (var p in m_Options.Values)
                {
                    if (JToken.DeepEquals(before[p.Name], after[p.Name])) continue;
                    string reason = Disabled(p.Name, after);
                    if (!import && reason != null && updates[p.Name] != null && p.Name != "BrushStopAllZoned" && p.Name != "BlockPaintAvoidEmptyZones")
                        return BridgeResponse.Error(409, p.Name + " is disabled. " + reason);
                    changes[p.Name] = new JObject { ["before"] = before[p.Name], ["after"] = after[p.Name] };
                }
                bool write = !dryRun && changes.Count != 0;
                if (write)
                {
                    try
                    {
                        foreach (var p in changes.Properties())
                        {
                            var property = m_Options[p.Name];
                            property.SetValue(m_Settings, ConvertValue(property, after[p.Name]));
                        }
                        apply();
                        if (!JToken.DeepEquals(after, Snapshot())) throw new InvalidOperationException("settings readback mismatch");
                    }
                    catch (Exception)
                    {
                        foreach (var p in m_Options.Values) p.SetValue(m_Settings, ConvertValue(p, before[p.Name]));
                        apply();
                        return BridgeResponse.Error(500, "could not verify settings. Previous values reapplied");
                    }
                }
                return BridgeResponse.Json(new
                {
                    scope = "global", dryRun, applied = write, changes, current = Snapshot(),
                    note = write ? "Verified in memory. The game's settings writer saves asynchronously." : "Settings unchanged."
                });
            }
        }

        internal static string PmSettingsRequest(string raw, out JObject input)
        {
            input = null;
            if (string.IsNullOrWhiteSpace(raw)) return "provide a JSON object";
            try
            {
                using var reader = new JsonTextReader(new StringReader(raw)) { MaxDepth = 16, DateParseHandling = DateParseHandling.None };
                input = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) return "unexpected trailing data";
            }
            catch (JsonException) { return "invalid or duplicate settings input"; }
            if (input["action"]?.Type != JTokenType.String) return "supply a settings action";
            string action = (string)input["action"];
            foreach (var field in input.Properties())
            {
                bool valid = field.Name switch
                {
                    "action" => true,
                    "dryRun" or "confirmGlobal" => field.Value.Type == JTokenType.Boolean,
                    "changes" => action == "set" && field.Value is JObject,
                    "data" => action == "import" && field.Value is JObject,
                    "file" => action == "importEverything" && field.Value.Type == JTokenType.String && PmBackupName((string)field.Value),
                    "ticket" or "confirmation" => PmConfirmation(action) != null && field.Value.Type == JTokenType.String,
                    _ => false,
                };
                if (!valid) return "invalid option for " + action + ": " + field.Name;
            }
            if (action == "set" && input["changes"] == null) return "supply changes";
            if (action == "import" && input["data"] == null) return "supply data";
            if (action == "importEverything" && input["file"] == null) return "supply an exact native backup filename";
            if (action != "set" && action != "import" && PmConfirmation(action) == null) return "unknown settings action";
            if ((bool?)input["dryRun"] == false && (bool?)input["confirmGlobal"] != true)
                return "persistent Placemaker changes require confirmGlobal=true";
            return null;
        }

        internal static string PmConfirmation(string action) => action switch
        {
            "backup" => "BACK UP PLACEMAKER",
            "importEverything" => "REPLACE PLACEMAKER SETTINGS AND LIBRARIES",
            "exportStudio" => "EXPORT STUDIO",
            "restoreShippedPaints" => "RESTORE SHIPPED PAINTS",
            "resetBrushRules" => "RESET BRUSH RULES",
            "resetKeys" => "RESET PLACEMAKER KEYS",
            "resetDefaults" => "RESET PLACEMAKER DEFAULTS",
            "resetStudioPaints" => "RESET STUDIO PAINTS",
            "removeEverything" => "REMOVE ALL PLACEMAKER GROUPS",
            _ => null,
        };

        internal sealed class PmMaintenancePreview
        {
            internal readonly string Ticket = Guid.NewGuid().ToString("N");
            internal readonly DateTime Created = DateTime.UtcNow;
            internal string Action, Snapshot;
            internal int Generation;

            public bool Matches(JObject input, int generation, string snapshot) =>
                Generation == generation && Action == (string)input["action"] &&
                (DateTime.UtcNow - Created).TotalMinutes < 3 && Ticket == (string)input["ticket"]
                && PmConfirmation(Action) == (string)input["confirmation"] && Snapshot == snapshot;
        }

        private PmMaintenancePreview m_PmMaintenancePreview;
        private Task<object> m_PmStudioExport;

        private BridgeResponse PlacemakerSettings(BridgeRequest request, Assembly mod)
        {
            object settings = PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Game.Tool.ToolRegistration"), "Settings");
            if (settings?.GetType() != PmProjectApi.TypeOf(mod, "Game.Settings.PlacemakerSettings"))
                return BridgeResponse.Error(503, "Placemaker settings unavailable");
            var panel = new PmSettingsPanel(settings);
            if (request.Path == "/placemaker/settings")
            {
                if (request.Method != "GET" || request.Query.Keys.Any(k => k != "name" && k != "section" && k != "action"))
                    return BridgeResponse.Error(400, "use GET with action, name or section");
                request.Query.TryGetValue("action", out string read);
                request.Query.TryGetValue("name", out string name);
                request.Query.TryGetValue("section", out string section);
                if (read == null || read == "list") return panel.List(name, section);
                if (name != null || section != null) return BridgeResponse.Error(400, "filters only apply to list");
                if (read == "export")
                    return BridgeResponse.Json(new { data = new { kind = "placemaker-settings", format = 1, options = panel.Snapshot() } });
                if (read == "backups")
                    return BridgeResponse.Json(new { backups = PmBackups(mod).Select(file =>
                        new { file = file.Name, bytes = file.Length, modifiedUtc = file.LastWriteTimeUtc }) });
                if (read == "exportStatus")
                    return BridgeResponse.Json(new { pending = m_PmStudioExport?.IsCompleted == false,
                        result = m_PmStudioExport?.IsCompleted == true ? m_PmStudioExport.Result : null });
                return BridgeResponse.Error(400, "expected list, export, backups or exportStatus");
            }

            if (request.Path != "/build/placemaker/settings" || request.Method != "POST" || request.Query.Count != 0)
                return BridgeResponse.Error(405, "settings changes require a POST body");
            string problem = PmSettingsRequest(request.Body, out JObject input);
            if (problem != null) return BridgeResponse.Error(400, problem);
            string action = (string)input["action"];
            bool dry = (bool?)input["dryRun"] ?? true;
            object tool = PlacemakerTool(mod);
            if (!dry && ((bool)PmProjectApi.Read(PmProjectApi.Build(mod), "Busy") || (bool)PmProjectApi.Read(tool, "IsActive")
                || GridToolsBusy() || m_PmStudioExport?.IsCompleted == false))
                return BridgeResponse.Error(409, "finish the current Placemaker operation first");
            if (action != "set" && action != "import")
            {
                // In a hot reload the request lives in the original host assembly.
                var generation = typeof(BridgeRequest).GetField("Generation", BindingFlags.Instance | BindingFlags.NonPublic);
                if (generation == null) return BridgeResponse.Error(503, "cannot verify the loaded city");
                return PmMaintenance(mod, (int)generation.GetValue(request), input, settings, panel, tool, dry);
            }

            JObject changes = input["changes"] as JObject;
            if (action == "import")
            {
                problem = PmSettingsImport((JObject)input["data"], panel.Snapshot(), out changes);
                if (problem != null) return BridgeResponse.Error(400, problem);
            }
            return panel.Change(changes, action == "import", dry, () =>
            {
                // ApplyAndSave calls PlacemakerSettings.Apply, which pushes the
                // options to the build, pricing, parking and preview systems.
                ((Setting)settings).ApplyAndSave();
                tool.GetType().GetMethod("Touch", BindingFlags.NonPublic | BindingFlags.Instance,
                    null, Type.EmptyTypes, null)?.Invoke(tool, null);
            });
        }

        internal static string PmSettingsImport(JObject data, JObject current, out JObject changes)
        {
            changes = null;
            if (data?["kind"]?.Type != JTokenType.String || data["format"]?.Type != JTokenType.Integer
                || data["format"].ToString() != "1" || !(data["options"] is JObject fields))
                return "expected a Placemaker settings export with format 1 and options";
            if ((string)data["kind"] == "placemaker-settings" && data.Count == 3)
                changes = fields;
            else if ((string)data["kind"] == "placemaker-export")
            {
                // Native Import overwrites files, erases omitted libraries and
                // restores a different city's settings. Only map panel options.
                changes = new JObject();
                foreach (var p in fields.Properties())
                    if (current[p.Name] != null) changes[p.Name] = p.Value;
            }
            else return "unknown settings export";
            return changes.Count > 0 ? null : "no supported panel settings";
        }

        private const int PmBackupLimit = 8 * 1024 * 1024;
        private static readonly string[] PmLibraries = { "presets.json", "defaults.json", "polish-looks.json" };

        // Require a single portable filename even on a host that treats Windows
        // separators, device names or alternate data streams as ordinary text.
        internal static bool PmBackupName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 180 || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                || name[0] == '.' || name.Trim() != name || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c))) return false;
            string stem = name.Split('.')[0].Trim().ToUpperInvariant();
            return stem != "CON" && stem != "PRN" && stem != "AUX" && stem != "NUL" && stem != "CONIN$" && stem != "CONOUT$" &&
                !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3]));
        }

        private static bool PmLinked(FileSystemInfo file) => (file.Attributes & FileAttributes.ReparsePoint) != 0;

        private static IEnumerable<FileInfo> PmBackups(Assembly mod)
        {
            Type backup = PmProjectApi.TypeOf(mod, "Game.Settings.SettingsBackup");
            var folder = new DirectoryInfo(PmProjectApi.Text(backup, "Folder"));
            if (!folder.Exists || PmLinked(folder) || PmLinked(folder.Parent)) return Array.Empty<FileInfo>();
            return ((IEnumerable<FileInfo>)PmProjectApi.Call(backup, "List")).Where(f =>
                PmBackupName(f.Name) && !PmLinked(f) && f.Length > 0 && f.Length <= PmBackupLimit);
        }

        private static JObject PmBackupObject(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, MaxDepth = 48 };
            var value = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read() || value.Descendants().Any(v => v.Type == JTokenType.Constructor ||
                v is JProperty p && p.Name.StartsWith("$", StringComparison.Ordinal))) throw new JsonReaderException("unsupported data");
            return value;
        }

        // Validate every member before invoking the native import UI
        // action. A JSON upload is deliberately never a source for this path.
        internal static string PmBackupManifest(string text, PmSettingsPanel panel, out JObject data)
        {
            data = null;
            try
            {
                var file = PmBackupObject(text);
                if ((string)file["kind"] != "placemaker-export" || !JToken.DeepEquals(file["format"], new JValue(1)) ||
                    file["made"]?.Type != JTokenType.String || file["mod"]?.Type != JTokenType.String ||
                    !(file["options"] is JObject options) || !panel.CanRestore(options) ||
                    !(file["files"] is JObject files) || files.Count > 1024 ||
                    (file["city"] != null && file["city"].Type != JTokenType.String))
                    return "expected a complete, compatible native Placemaker v1 backup";
                if (file["citySettings"] != null)
                {
                    if (!(file["citySettings"] is JObject city)) return "invalid Outgrow city settings";
                    foreach (var p in city.Properties())
                    {
                        if (p.Name == "zoneTypes" || p.Name == "kindTypes")
                        {
                            if (!(p.Value is JObject map) || map.Properties().Any(q => q.Value.Type != JTokenType.String))
                                return "invalid Outgrow look mappings";
                        }
                        else if (p.Value.Type != JTokenType.Boolean) return "invalid Outgrow city switch";
                    }
                }
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in files.Properties())
                {
                    bool recipe = p.Name.StartsWith("Recipes/", StringComparison.Ordinal) && PmBackupName(p.Name.Substring(8));
                    if ((!recipe && !PmLibraries.Contains(p.Name)) || !names.Add(p.Name) || p.Value.Type != JTokenType.String)
                        return "unsafe, repeated or unknown backup file";
                    var part = PmBackupObject((string)p.Value);
                    bool valid = p.Name switch
                    {
                        "presets.json" => part["presets"] is JArray,
                        "defaults.json" => part["layers"] is JObject,
                        "polish-looks.json" => part["looks"] is JArray,
                        _ => (part["root"] as JObject ?? part)["layer"]?.Type == JTokenType.String &&
                            !string.IsNullOrWhiteSpace((string)(part["root"] as JObject ?? part)["layer"]),
                    };
                    if (!valid) return "incompatible native library or recipe";
                }
                data = file;
                return null;
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException || ex is InvalidCastException || ex is OverflowException)
            {
                return "invalid JSON in Placemaker backup";
            }
        }

        private BridgeResponse PmRestoreBackup(Assembly mod, int generation, JObject input, object settings,
            PmSettingsPanel panel, bool dry)
        {
            var file = PmBackups(mod).FirstOrDefault(f => f.Name == (string)input["file"]);
            if (file == null) return BridgeResponse.Error(404, "choose an exact filename from settings action backups");
            // Keep the same source open for shared reads through SettingsBackup.Import.
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > PmBackupLimit) return BridgeResponse.Error(400, "backup exceeds 8 MiB");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            string text = reader.ReadToEnd();
            string problem = PmBackupManifest(text, panel, out var data);
            if (problem != null) return BridgeResponse.Error(400, problem);
            var files = (JObject)data["files"];
            var folder = file.Directory.Parent;
            var recipes = new DirectoryInfo(Path.Combine(folder.FullName, "Recipes"));
            string Target(string key) => Path.Combine(folder.FullName, key.Replace('/', Path.DirectorySeparatorChar));
            // Both native import and the pre-import backup use fixed .tmp siblings.
            if ((recipes.Exists && (PmLinked(recipes) || recipes.EnumerateFileSystemInfos().Any(PmLinked))) ||
                file.Directory.EnumerateFileSystemInfos().Any(PmLinked) ||
                folder.EnumerateFileSystemInfos().Any(f => PmLinked(f) && PmLibraries.Any(n =>
                    string.Equals(n, f.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(n + ".tmp", f.Name, StringComparison.OrdinalIgnoreCase))))
                return BridgeResponse.Error(409, "restore requires ordinary files and folders without links");
            string[] writes = files.Properties().Select(p => p.Name).ToArray();
            string[] deletes = PmLibraries.Where(n => files[n] == null && File.Exists(Target(n))).ToArray();
            if (writes.Any(n => Directory.Exists(Target(n)) || File.Exists(Target(n) + ".tmp") || Directory.Exists(Target(n) + ".tmp")))
                return BridgeResponse.Error(409, "library destination busy or invalid");
            using var hash = SHA256.Create();
            var impact = new
            {
                file = file.Name, made = (string)data["made"], mod = (string)data["mod"], city = (string)data["city"],
                citySettings = data["citySettings"] != null, optionCount = ((JObject)data["options"]).Count,
                create = writes.Where(n => !File.Exists(Target(n))).ToArray(),
                replace = writes.Where(n => File.Exists(Target(n))).ToArray(), delete = deletes,
                digest = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "")
            };
            var changes = writes.Concat(deletes).Select(n => new FileInfo(Target(n))).Where(f => f.Exists)
                .Select(f => new { f.Name, f.LastWriteTimeUtc, f.Length });
            var gate = PmConfirmMaintenance(input, generation, impact,
                "Backs up the current state, replaces global options (including hidden settings) and listed files, deletes omitted shared libraries and applies backed-up Outgrow settings to this city. Unlisted recipes remain. File writes are not transactional.",
                dry, JsonConvert.SerializeObject(new { changes, current = panel.Snapshot() }));
            if (gate != null) return gate;
            var native = PmProjectApi.TypeOf(mod, "Game.Settings.SettingsBackup");
            string saved = (string)PmProjectApi.Call(native, "Export", settings, "MCP-before-" + Guid.NewGuid().ToString("N") + "-");
            if (string.IsNullOrEmpty(saved) || !File.Exists(saved) || new FileInfo(saved).Length == 0)
                return BridgeResponse.Error(500, "pre-import backup failed. Restore cancelled");
            string recovery = Path.GetFileName(saved);
            try
            {
                if ((bool)PmProjectApi.Call(native, "Import", settings, file.Name) &&
                    deletes.All(n => !File.Exists(Target(n))) && writes.All(n => File.ReadAllText(Target(n)) == (string)files[n]))
                    return BridgeResponse.Json(new { action = "importEverything", dryRun = false, recovery, impact, current = panel.Snapshot() });
            }
            catch (Exception) { /* Preserve the recovery name even after a partial native import. */ }
            return BridgeResponse.Error(500, "restore may be partial. Inspect the current library. Recovery backup: " + recovery);
        }

        private BridgeResponse PmConfirmMaintenance(JObject input, int generation, object impact,
            string warning, bool dry, string state = null)
        {
            string action = (string)input["action"];
            string snapshot = JsonConvert.SerializeObject(impact) + state;
            if (dry)
            {
                var preview = new PmMaintenancePreview { Action = action, Generation = generation, Snapshot = snapshot };
                m_PmMaintenancePreview = preview;
                return BridgeResponse.Json(new { action, dryRun = true, impact, warning, ticket = preview.Ticket,
                    confirmation = PmConfirmation(action), validSeconds = 180 });
            }
            if (m_PmMaintenancePreview == null || !m_PmMaintenancePreview.Matches(input, generation, snapshot))
                return BridgeResponse.Error(409, "preview this action again. A fresh matching ticket and confirmation are required");
            m_PmMaintenancePreview = null;
            return null;
        }

        private BridgeResponse PmMaintenance(Assembly mod, int generation, JObject input, object settings,
            PmSettingsPanel panel, object tool, bool dry)
        {
            string action = (string)input["action"];
            if (action == "importEverything") return PmRestoreBackup(mod, generation, input, settings, panel, dry);
            object impact;
            object library = null;
            string warning;
            if (action == "removeEverything")
            {
                object groups = PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Game.Services"), "Groups");
                var ids = PmProjectApi.Items(groups, "AllGroups").Cast<int>().OrderBy(i => i).ToArray();
                int members = 0;
                var records = new List<string>();
                foreach (int id in ids)
                {
                    if (!PmGroupRecord(groups, id, out var entity) || PmGroupCall<bool>(groups, "IsRemoving", id))
                        return BridgeResponse.Error(409, "wait until Placemaker group changes finish");
                    records.Add(PmGroupId(entity));
                    members += PmGroupField<int>(PmGroupCall<object>(groups, "Get", id), "MemberCount");
                }
                impact = new { groups = ids.Length, members, ids, records };
                warning = "Requests removal of every Placemaker group in this city. Standalone buildings, terrain, streets and zoning can remain. Save first.";
            }
            else if (action == "exportStudio" || action == "restoreShippedPaints" || action == "resetStudioPaints")
            {
                library = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Game.Studio.StudioLibrary"), "Ensure");
                if (library == null || !(bool)PmProjectApi.Read(library, "IsLoaded"))
                    return BridgeResponse.Error(409, "Studio library is loading");
                if (!dry && ((bool)PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Game.Studio.StudioExportAll"), "Working") ||
                    (bool)PmProjectApi.Read(PmProjectApi.TypeOf(mod, "Game.Studio.StudioFiles"), "Busy")))
                    return BridgeResponse.Error(409, "wait for the Studio writer to finish");
                var counts = ((int mine, int changed, int deleted))PmProjectApi.Call(library, "ResetCounts");
                impact = new
                {
                    paints = PmProjectApi.Read(library, "PaintCount"), blends = PmProjectApi.Read(library, "BlendCount"),
                    playerPaints = counts.mine, changed = counts.changed, deleted = counts.deleted,
                    missingShipped = ((ICollection)PmProjectApi.Call(library, "MissingShipped")).Count
                };
                warning = action == "exportStudio" ? "Exports paints, smart blends and referenced images into a new folder under ModsData/Placemaker. Decals are excluded."
                    : action == "restoreShippedPaints" ? "Adds fresh copies of missing original paints, retaining your edits."
                    : "Deletes personal Studio paints, resets shipped paints and blends, and clears Studio undo history. Export Studio first.";
            }
            else if (action == "resetKeys")
            {
                impact = panel.Keys();
                warning = "Resets Placemaker's five key bindings to their shipped assignments.";
            }
            else
            {
                impact = panel.Snapshot();
                warning = action == "resetDefaults" ? "Resets global Placemaker options, including hidden defaults, and clears player layer defaults. Back up first."
                    : action == "resetBrushRules" ? "Resets Placemaker brush, zoning constraints, outline and fill rules including hidden bucket walls."
                    : "Writes a new native backup of options, defaults, looks, presets, recipes and available city settings under ModsData/Placemaker/Exports.";
            }
            string snapshot = null;
            if (action == "resetStudioPaints")
                snapshot += JsonConvert.SerializeObject(PmProjectApi.Items(library, "Paints").Concat(PmProjectApi.Items(library, "Blends"))
                    .Select(item => new { id = PmProjectApi.Read(item, "Id"), version = PmProjectApi.Read(item, "Version") }));
            var gate = PmConfirmMaintenance(input, generation, impact, warning, dry, snapshot);
            if (gate != null) return gate;
            object result;
            switch (action)
            {
                case "backup":
                    string path = (string)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Game.Settings.SettingsBackup"),
                        "Export", settings, "MCP-" + Guid.NewGuid().ToString("N").Substring(0, 12) + "-");
                    if (string.IsNullOrEmpty(path)) return BridgeResponse.Error(500, "Placemaker could not export the backup");
                    result = new { file = Path.GetFileName(path) };
                    break;
                case "exportStudio":
                    return PmStudioBackup(mod, library);
                case "restoreShippedPaints":
                    result = new { added = PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Game.Studio.StudioBringBack"), "Run") };
                    break;
                case "resetStudioPaints":
                    var reset = ((int restored, int added, int removed))PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Game.Studio.StudioReset"), "Run");
                    result = new { reset.restored, reset.added, reset.removed };
                    break;
                case "removeEverything":
                    result = new { removalRequests = (int)PmProjectApi.Call(tool, "RemoveEverything"),
                        note = "Removal is asynchronous. Check cs2_placemaker_groups." };
                    break;
                case "resetBrushRules":
                case "resetDefaults":
                case "resetKeys":
                    string property = action == "resetKeys" ? "ResetKeys" : action == "resetDefaults" ? "ResetDefaults" : "ResetBrushRules";
                    var button = settings.GetType().GetProperty(property);
                    if (button == null || !button.IsDefined(typeof(SettingsUIButtonAttribute)) || button.IsDefined(typeof(SettingsUIHiddenAttribute)))
                        return BridgeResponse.Error(409, "native reset action unavailable");
                    button.SetValue(settings, true);
                    result = action == "resetKeys" ? (object)panel.Keys() : panel.Snapshot();
                    break;
                default: return BridgeResponse.Error(400, "invalid maintenance action");
            }
            return BridgeResponse.Json(new { action, dryRun = false, requested = true, warning, result });
        }

        // StudioExportAll.Start opens Explorer when done. Invoke only its native
        // worker on cloned definitions with paths supplied by the mod itself.
        private BridgeResponse PmStudioBackup(Assembly mod, object library)
        {
            Type exporter = PmProjectApi.TypeOf(mod, "Game.Studio.StudioExportAll");
            var method = exporter.GetMethod("Write", BindingFlags.Static | BindingFlags.Public);
            var listType = method.GetParameters()[0].ParameterType;
            IList Copy(string field)
            {
                var copies = (IList)Activator.CreateInstance(listType);
                foreach (object item in PmProjectApi.Items(library, field))
                    if (item != null) copies.Add(PmProjectApi.Call(item, "Clone"));
                return copies;
            }
            var paths = PmProjectApi.TypeOf(mod, "Game.Settings.ModPaths");
            string root = PmProjectApi.Text(paths, "ModFolder"), data = PmProjectApi.Text(paths, "DataFolder");
            string images = PmProjectApi.Text(PmProjectApi.TypeOf(mod, "Game.Studio.StudioFiles"), "Images");
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(data) || string.IsNullOrEmpty(images))
                return BridgeResponse.Error(409, "Studio export folders unavailable");
            string folder = "Studio export MCP-" + Guid.NewGuid().ToString("N");
            object[] args = { Copy("Paints"), Copy("Blends"), Path.Combine(root, "Recipes", "studio"), images, Path.Combine(data, folder) };
            m_PmStudioExport = Task.Run<object>(() =>
            {
                try
                {
                    object summary = method.Invoke(null, args);
                    return new
                    {
                        folder = Path.GetFileName(PmProjectApi.Text(summary, "Folder")),
                        paints = PmProjectApi.Read(summary, "Paints"), blends = PmProjectApi.Read(summary, "Blends"),
                        images = PmProjectApi.Read(summary, "Images"), missingImages = PmProjectApi.Read(summary, "MissingImages"),
                        missingParts = PmProjectApi.Read(summary, "MissingParts")
                    };
                }
                catch (Exception) { return new { error = "Studio export failed. Inspect the Placemaker log" }; }
            });
            return BridgeResponse.Json(new { action = "exportStudio", dryRun = false, pending = true, folder,
                note = "Check cs2_placemaker_settings with action exportStatus for the result." });
        }
    }
}
