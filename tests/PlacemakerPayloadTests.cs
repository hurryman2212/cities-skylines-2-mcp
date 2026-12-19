using System;
using Newtonsoft.Json;

namespace CS2MCP
{
    public static class PlacemakerPayloadTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool ok, string why)
            {
                if (!ok) throw new Exception(why);
                checks++;
            }
            BridgeRequest Post(string body, string route = "project") =>
                new BridgeRequest { Method = "POST", Path = "/build/placemaker/" + route, Body = body };

            string text = "도시 + & = % " + new string('x', 20000);
            string payload = JsonConvert.SerializeObject(new { dryRun = "true", settings = text, seed = "27" });
            foreach (string route in new[] { "project", "group", "studio", "outgrow" })
            {
                var r = Post(payload, route);
                Check(RequestHandlers.PmReadPayload(r) == null && r.Query["settings"] == text &&
                    r.TryGetBool("dryRun", out bool dry) && dry, "intact large preview " + route);
            }
            var commit = Post("{\"dryRun\":\"false\",\"group\":\"42\"}", "group");
            Check(RequestHandlers.PmReadPayload(commit) == null && commit.Query["dryRun"] == "false", "explicit commit");
            foreach (string body in new[] {
                null, "", "{}", "[]", "{", "{\"type\":\"foo\"}", "{\"dryRun\":\"false\"}",
                "{\"dryRun\":false,\"type\":\"park\"}", "{\"dryRun\":\"no\",\"type\":\"park\"}",
                "{\"dryRun\":\"true\",\"type\":{}}", "{\"dryRun\":\"false\",\"dryRun\":\"true\"}",
                "{\"dryRun\":\"true\",\"DryRun\":\"false\"}", payload + "{}"
            })
            {
                var r = Post(body);
                Check(RequestHandlers.PmReadPayload(r) != null && r.Query.Count == 0, "invalid input fails atomically");
            }
            var conflict = Post(payload);
            conflict.Query["dryRun"] = "false";
            Check(RequestHandlers.PmReadPayload(conflict) != null, "reject split transports");
            var small = Post(null);
            small.Query["type"] = "park";
            Check(RequestHandlers.PmReadPayload(small) == null && small.Query["type"] == "park", "existing small queries");
            foreach (string route in new[] { "design", "material", "palette", "options" })
            {
                var other = Post("{\"dryRun\":true}", route);
                Check(RequestHandlers.PmReadPayload(other) == null && other.Query.Count == 0, "dedicated body " + route);
            }
            return checks;
        }
    }
}
