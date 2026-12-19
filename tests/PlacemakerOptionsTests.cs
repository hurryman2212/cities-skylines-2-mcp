using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
using ParkInput = CS2MCP.RequestHandlers.PmParkInput;

namespace CS2MCP
{
    public static class PlacemakerOptionsTests
    {
        // The native enabled switch shares the overrides dictionary.
        private sealed class ParkSettings
        {
            public bool KeepVanilla = true;
            public Dictionary<string, double> Overrides = new Dictionary<string, double>();
            public bool Enabled
            {
                get => !Overrides.ContainsKey("enabled");
                set
                {
                    if (value) Overrides.Remove("enabled");
                    else Overrides["enabled"] = 0;
                }
            }
        }

        public static int Run()
        {
            int checks = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new Exception(label);
                checks++;
            }

            var settings = new ParkSettings();
            void Apply(string raw)
            {
                var input = new ParkInput();
                Check(input.Parse(raw) == null, "park settings should parse");
                input.Apply(settings);
            }
            Apply(@"{""enabled"":false,""overrides"":{""entertainment"":1.5,""leisure"":125,""upkeep"":0}}");
            Check(!settings.Enabled && settings.KeepVanilla && settings.Overrides["entertainment"] == 1.5,
                "overrides preserve the default vanilla band");
            Apply(@"{""keepVanilla"":false,""overrides"":{""coverageRange"":10000,""coverageCapacity"":100,""attractiveness"":175}}");
            Check(!settings.Enabled && !settings.KeepVanilla && settings.Overrides.Count == 7, "six stats and enabled flag");
            Apply(@"{""reset"":true}");
            Check(settings.KeepVanilla && !settings.Enabled && settings.Overrides.Count == 1, "reset retains the enabled switch");
            Apply(@"{""enabled"":true,""reset"":true,""overrides"":{""upkeep"":50}}");
            Check(settings.Enabled && settings.Overrides.Count == 1 && settings.Overrides["upkeep"] == 50,
                "reset runs before explicit changes");
            foreach (string bad in new[]
            {
                "", "null", "[]", "{}", @"{""enabled"":null}", @"{""keepVanilla"":1}", @"{""enabled"":true,""enabled"":false}",
                @"{""unknown"":true}", @"{""overrides"":[]}", @"{""overrides"":{""coverageRange"":0}}",
                @"{""overrides"":{""coverageCapacity"":125}}", @"{""overrides"":{""leisure"":126}}",
                @"{""overrides"":{""upkeep"":NaN}}", @"{""overrides"":{""upkeep"":-1}}",
                @"{""overrides"":{""enabled"":0}}", @"{""overrides"":{""attractiveness"":""7""}}",
                @"{""overrides"":{""upkeep"":100,""upkeep"":200}}", @"{""overrides"":{""entertainment"":1.2}}",
            })
                Check(new ParkInput().Parse(bad) != null, "invalid park options " + bad);

            var request = new BridgeRequest();
            var looks = new[] { "garden", "tidy", new string('한', 21) };
            int writes = 0;
            string current = "garden";
            BridgeResponse Change(string zone = "EU Residential Low") =>
                RequestHandlers.PmChangeZoneStyle(request, zone, looks, current, "tidy", selected =>
                {
                    writes++;
                    return current = selected;
                });
            JObject Read(BridgeResponse result) => JObject.Parse(Encoding.UTF8.GetString(result.Body));
            Check(Change().Status == 400, "look required");
            request.Query["look"] = "off";
            var preview = Read(Change());
            Check((bool)preview["dryRun"] && (bool)preview["wouldChange"] && !(bool)preview["changed"]
                && (string)preview["previousOverride"] == "garden" && writes == 0, "preview leaves state alone");
            request.Query["dryRun"] = "0";
            Check(Change().Status == 400 && writes == 0, "reject ambiguous commit");
            request.Query["dryRun"] = "false";
            Check(Change("kind:office").Status == 400 && Change(new string('한', 42)).Status == 400,
                "reserved and truncated zone keys");
            request.Query["look"] = "missing";
            Check(Change().Status == 400, "unknown style");
            request.Query["look"] = looks[2];
            Check(Change().Status == 400 && writes == 0, "reject UTF-8 truncation");
            request.Query["look"] = "off";
            Check((bool)Read(Change())["changed"] && current == "off", "opt one zone out");
            Check(!(bool)Read(Change())["changed"] && writes == 1, "idempotent");
            request.Query["look"] = "inherit";
            Check((string)Read(Change())["resultingLook"] == "tidy" && current == null, "clear override");
            request.Query["look"] = "garden";
            Check(Change().Status == 200 && current == "garden" && writes == 3, "restore the original override");
            Check(RequestHandlers.PmChangeZoneStyle(request, "a", looks, "tidy", "off", _ => "wrong").Status == 500,
                "readback mismatch must not report success");
            return checks;
        }
    }
}
