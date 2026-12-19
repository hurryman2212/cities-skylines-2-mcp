using System;
using System.Linq;
using System.Reflection;
using Game.Input;
using Game.Modding;
using Game.Settings;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        internal sealed class ModBindingInput
        {
            internal static readonly string[] Platter = { "PlatterOpenPanel", "PlatterToggleRender", "PlatterToggleSpawn",
                "PlatterDepthIncreaseAction", "PlatterDepthDecreaseAction", "PlatterWidthIncreaseAction", "PlatterWidthDecreaseAction" };
            internal static readonly string[] Placemaker = { "ToggleTool", "Primary", "Undo", "Redo", "RedoAlt" };
            internal static readonly string[] Keys = Enum.GetNames(typeof(BindingKeyboard))
                .Where(k => k != "None" && k != "Escape").ToArray();
            internal string Action, Key;
            internal string[] Modifiers;
            internal bool Inspect, DryRun = true, Reset;

            internal string Parse(BridgeRequest request, bool platter)
            {
                string path = platter ? "/platter/bindings" : "/placemaker/bindings";
                if (request.Query.Count != 0) return "binding changes take JSON only";
                Inspect = request.Method == "GET" && request.Path == path;
                if (Inspect) return string.IsNullOrEmpty(request.Body) ? null : "unexpected GET body";
                if (request.Method != "POST" || request.Path != "/build" + path || string.IsNullOrEmpty(request.Body)
                    || request.Body.Length > 1024) return "invalid binding request";
                JObject body;
                try { body = JObject.Parse(request.Body, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }); }
                catch (JsonException) { return "invalid binding JSON"; }
                foreach (var field in body.Properties())
                    switch (field.Name)
                    {
                        case "reset": case "dryRun":
                            if (field.Value.Type != JTokenType.Boolean) return "reset and dryRun must be booleans";
                            break;
                        case "action": case "key":
                            if (field.Value.Type != JTokenType.String) return "action and key must be names";
                            break;
                        case "modifiers":
                            if (!(field.Value is JArray parts) || parts.Count > 3 ||
                                parts.Any(x => x.Type != JTokenType.String || ((string)x != "ctrl" && (string)x != "shift" && (string)x != "alt")))
                                return "modifiers must be a list of ctrl, shift or alt";
                            Modifiers = parts.Values<string>().ToArray();
                            if (Modifiers.Distinct().Count() != Modifiers.Length) return "duplicate modifier";
                            break;
                        default: return "unknown binding field";
                    }
                Action = (string)body["action"];
                Key = (string)body["key"];
                DryRun = (bool?)body["dryRun"] ?? true;
                Reset = (bool?)body["reset"] ?? false;
                if (!(platter ? Platter : Placemaker).Contains(Action)) return "unknown mod keyboard action";
                if (Reset) return Key == null && Modifiers == null ? null : "reset takes no key or modifiers";
                return Keys.Contains(Key) ? null : "provide a named keyboard key or reset=true";
            }

            internal SettingsUIKeyboardBindingAttribute Target(SettingsUIKeyboardBindingAttribute defaults, string[] previous)
            {
                if (Reset) return defaults;
                var mods = Modifiers ?? previous;
                return new SettingsUIKeyboardBindingAttribute((BindingKeyboard)Enum.Parse(typeof(BindingKeyboard), Key), Action,
                    alt: mods.Contains("alt"), ctrl: mods.Contains("ctrl"), shift: mods.Contains("shift"));
            }
        }

        // Read effective bindings, including changes made in the options UI.
        // The settings attribute is the factory default, even on a mod loaded
        // with saved overrides. Never edit the underlying input action map.
        private BridgeResponse ModBindings(BridgeRequest request, Assembly mod)
        {
            bool platter = mod.GetType("Platter.PlatterMod") != null;
            var input = new ModBindingInput();
            string issue = input.Parse(request, platter);
            if (issue != null) return BridgeResponse.Error(400, issue);
            bool attempted = false;
            try
            {
                var settings = (ModSetting)(platter
                    ? mod.GetType("Platter.PlatterMod").GetProperty("Settings", BindingFlags.Instance | BindingFlags.NonPublic)
                        .GetValue(PmProjectApi.Read(mod.GetType("Platter.PlatterMod"), "Instance"))
                    : PmProjectApi.Read(mod.GetType("Placemaker.Game.Tool.ToolRegistration", true), "Settings"));
                if (settings == null || !settings.keyBindingRegistered || settings.GetType().Assembly != mod)
                    return BridgeResponse.Error(409, "mod keyboard actions unavailable");
                ProxyBinding Read(string action) => settings.GetAction(action).bindings.Single(b => b.isKeyboard
                    && b.mapName == settings.id && b.actionName == action && b.component == ActionComponent.Press);
                SettingsUIKeyboardBindingAttribute Default(string action)
                {
                    var property = settings.GetType().GetProperty(platter ? action : action + "Binding");
                    var attr = property.GetCustomAttribute<SettingsUIKeyboardBindingAttribute>();
                    if (attr?.actionName != action || property.PropertyType != typeof(ProxyBinding))
                        throw new InvalidOperationException("unsupported binding");
                    return attr;
                }
                string[] Modifiers(ProxyBinding b) => b.modifiers.Select(m => m.m_Path.Substring("<Keyboard>/".Length).ToLowerInvariant()).ToArray();
                string[] Conflicts(ProxyBinding b) => b.conflicts.Where(c => c != b)
                    .Select(c => c.mapName + "/" + c.actionName).Distinct().Take(20).ToArray();
                var keys = ModBindingInput.Keys.ToDictionary(k =>
                    new SettingsUIKeyboardBindingAttribute((BindingKeyboard)Enum.Parse(typeof(BindingKeyboard), k)).control,
                    k => k, StringComparer.OrdinalIgnoreCase);
                object Chord(ProxyBinding b) => new
                {
                    key = b.isSet && keys.TryGetValue(b.path, out var k) ? k : null, modifiers = Modifiers(b),
                    path = b.path, conflicts = Conflicts(b)
                };
                if (input.Inspect)
                {
                    var bindings = (platter ? ModBindingInput.Platter : ModBindingInput.Placemaker).Select(action =>
                    {
                        var binding = Read(action);
                        var defaults = Default(action);
                        return new { action, current = Chord(binding), defaultKey = defaults.defaultKey.ToString(),
                            defaultModifiers = defaults.modifierControls.Select(m => m.Substring("<Keyboard>/".Length)).ToArray(),
                            binding.isKeyRebindable, binding.isModifiersRebindable };
                    }).ToArray();
                    return BridgeResponse.Json(new { bindings, keys = ModBindingInput.Keys, scope = "mod keyboard preferences" });
                }

                var original = Read(input.Action);
                var target = input.Target(Default(input.Action), Modifiers(original));
                if (string.IsNullOrEmpty(target.control) || !original.isKeyRebindable || original.developerOnly)
                    return BridgeResponse.Error(409, "action cannot be rebound");
                if (target.alt && (target.defaultKey == BindingKeyboard.F4 || target.defaultKey == BindingKeyboard.Tab ||
                    (target.ctrl && target.defaultKey == BindingKeyboard.Delete)))
                    return BridgeResponse.Error(400, "reserved system shortcut");
                // ProxyBinding is a value type. Replacing the modifier array
                // keeps the original intact for comparison and recovery.
                var desired = original;
                desired.path = target.control;
                desired.modifiers = target.modifierControls.Select(path => new ProxyModifier
                {
                    m_Component = original.component, m_Name = InputManager.GetModifierName(original.component), m_Path = path
                }).ToArray();
                if ((!original.isModifiersRebindable || !original.allowModifiers) &&
                    !Modifiers(original).OrderBy(x => x).SequenceEqual(Modifiers(desired).OrderBy(x => x)))
                    return BridgeResponse.Error(409, "action does not allow modifier changes");
                var before = Chord(original);
                bool changed = !ProxyBinding.PathEquals(original, desired);
                bool conflict = changed && Conflicts(desired).Length > 0;
                if (input.DryRun || !changed)
                    return BridgeResponse.Json(new { action = input.Action, dryRun = input.DryRun, applied = false,
                        before, proposed = Chord(desired), wouldChange = changed, canApply = !conflict });
                if (conflict) return BridgeResponse.Error(409, "keyboard shortcut conflicts with another action. Preview to see conflicts");
                attempted = true;
                try
                {
                    if (InputManager.instance.SetBinding(desired, out var actual) && ProxyBinding.PathEquals(actual, desired))
                    {
                        var current = Read(input.Action);
                        if (ProxyBinding.PathEquals(current, desired) && Conflicts(current).Length == 0)
                            return BridgeResponse.Json(new { action = input.Action, dryRun = false, applied = true, verified = true,
                                before, current = Chord(current) });
                    }
                }
                catch (Exception) { /* verify or restore this one action below */ }
                if (!ProxyBinding.PathEquals(Read(input.Action), original)) InputManager.instance.SetBinding(original, out _);
                return BridgeResponse.Error(409, ProxyBinding.PathEquals(Read(input.Action), original)
                    ? "game rejected the shortcut. The original binding is still active"
                    : "could not verify the original binding. Check mod keyboard settings");
            }
            catch (Exception)
            {
                return BridgeResponse.Error(409, attempted ? "check the current mod binding before retrying" : "registered mod keyboard actions unavailable");
            }
        }
    }
}
