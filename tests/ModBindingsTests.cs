using System;
using System.Linq;
using Game.Input;
using Game.Settings;
using Input = CS2MCP.RequestHandlers.ModBindingInput;

namespace CS2MCP
{
    public static class ModBindingsTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string message)
            {
                if (!ok) throw new Exception(message);
                count++;
            }
            var get = new BridgeRequest { Method = "GET", Path = "/placemaker/bindings" };
            var input = new Input();
            Check(input.Parse(get, false) == null && input.Inspect && input.DryRun, "inspect only");
            Check(new Input().Parse(get, true) != null, "route must match active mod");
            get.Query["key"] = "X";
            Check(new Input().Parse(get, false) != null, "no change via GET");
            get.Query.Clear();
            get.Body = "{}";
            Check(new Input().Parse(get, false) != null, "no GET overlay");
            bool Valid(string body, bool platter = false)
            {
                input = new Input();
                return input.Parse(new BridgeRequest { Method = "POST",
                    Path = platter ? "/build/platter/bindings" : "/build/placemaker/bindings",
                    Body = body.Replace('\'', '"') }, platter) == null;
            }
            var defaults = new SettingsUIKeyboardBindingAttribute(BindingKeyboard.Z, "Undo", ctrl: true);
            foreach (string name in Input.Platter)
                Check(Valid("{'action':'" + name + "','key':'F11'}", true) && input.DryRun, "Platter preview " + name);
            foreach (string name in Input.Placemaker)
                Check(Valid("{'action':'" + name + "','key':'Numpad8'}") && input.DryRun, "Placemaker preview " + name);
            Check(Valid("{'action':'Undo','key':'UpArrow','dryRun':false}") && !input.DryRun &&
                input.Target(defaults, new[] { "shift" }).shift, "explicit submit with retained modifier");
            Check(Valid("{'action':'Undo','key':'K','modifiers':[]}") &&
                !input.Target(defaults, new[] { "ctrl" }).modifierControls.Any(), "clear modifiers");
            Check(Valid("{'action':'Undo','reset':true}") && input.Target(defaults, new[] { "alt" }) == defaults,
                "restore declared factory key");
            Check(Valid("{'action':'Undo','key':'T','modifiers':['ctrl','shift']}"), "explicit keyboard combination");
            var change = input.Target(defaults, Array.Empty<string>());
            Check(change.control == "<Keyboard>/t" && change.ctrl && change.shift && !change.alt, "native paths");
            var keys = Input.Keys.Select(k => new SettingsUIKeyboardBindingAttribute((BindingKeyboard)Enum.Parse(typeof(BindingKeyboard), k)).control);
            Check(keys.All(k => k.StartsWith("<Keyboard>/", StringComparison.Ordinal)) &&
                keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() == Input.Keys.Length, "all keys resolve unambiguously");
            foreach (var body in new[] { "{}", "[]", "{", "{'action':'Undo'}", "{'action':'Undo','key':'None'}",
                "{'action':'Undo','key':'<Keyboard>/z'}", "{'action':'Undo','key':15}", "{'action':'Undo','key':'15'}",
                "{'action':'Undo','key':'Escape'}", "{'action':'Undo','key':'F1','dryRun':0}", "{'action':'Undo','key':'Z','reset':true}",
                "{'action':'Undo','reset':true,'modifiers':[]}", "{'action':'Undo','key':'A','modifiers':['ctrl','ctrl']}",
                "{'action':'Undo','key':'A','modifiers':['meta']}", "{'action':'Undo','key':'A','modifiers':[2]}",
                "{'action':'Undo','key':'A','modifiers':'shift'}", "{'action':'Undo','key':'A','force':true}",
                "{'action':'Undo','key':'A','key':'B'}", "{'action':'PlatterOpenPanel','key':'A'}", "{'action':'Move','key':'A'}" })
                Check(!Valid(body), "unexpected acceptance " + body);
            Check(!Valid("{'action':'Undo','key':'K'}", true), "no cross-mod writes");
            return count;
        }
    }
}
