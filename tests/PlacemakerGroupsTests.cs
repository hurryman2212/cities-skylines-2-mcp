using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public static class PlacemakerGroupsTests
    {
        // Match the public v2 contract without requiring the optional mod.
        private sealed class Registry
        {
            public bool HasWaterSources = true;
            public string CustomName = "old";
            public int MemberCount = 7;
            public int Writes;
            public bool Accept = true;
            public Registry Get(int id) => id == 5 ? this : null;
            public void Rename(int id, string name) { Writes++; if (Accept && id == 5) CustomName = name; }
            public bool RequestRemove(int id) { Writes++; return Accept && id == 5; }
            public bool Ungroup(int id) { Writes++; return Accept && id == 5; }
            internal int StopWater(int id) { Writes++; return id == 5 ? 2 : 0; }
        }

        private sealed class Job
        {
            public Job Status => this;
            public bool Busy => true;
            public int GroupId = 5;
            public string Phase = "Applying", MessageKey = "progress";
            public float Progress = 0.5f;
            public List<float3> ErrorPositions = new List<float3> { new float3(1f, 2f, 3f) };
            public List<object> Warnings = new List<object>();
            public object Audit = null;
        }

        private sealed class Settings
        {
            public Dictionary<string, object> Values = new Dictionary<string, object>
            {
                ["density"] = 0.8, ["trees"] = new[] { "oak", "pine" }, ["internal"] = new object(),
            };
        }

        private sealed class AuditRow
        {
            public string Reason;
            public int Count;
            public Dictionary<string, int> ByKind = new Dictionary<string, int>();
            public Dictionary<string, int> ByPrefab = new Dictionary<string, int>();
            public List<float3> Positions = new List<float3>();
        }

        private sealed class Audit
        {
            public int Planned = 359, Built = 284;
            public int LeftOut => 75;
            public int Kept => 96;
            public List<AuditRow> Reasons = new List<AuditRow>();
            public List<AuditRow> Rows() => Reasons;
        }

        private sealed class ParkRecord
        {
            public ParkRecord GetRecord(int id) => id == 5 ? this : null;
            public ParkRecord ParkStats;
            public ParkRecord Settings;
            public int Kind = 1, LeisureType = 2;
            public bool KeepVanilla = true;
            public bool Enabled => false;
            public Dictionary<string, double> Overrides = new Dictionary<string, double>
                { ["attractiveness"] = 150, ["enabled"] = 0 };
            public Dictionary<string, double> Applied = new Dictionary<string, double>
                { ["attractiveness"] = 20, ["attractiveness.inGame"] = 19, ["companion"] = 1,
                  ["coverageRange"] = double.NaN, ["unknown"] = 4 };
        }

        public static int Run()
        {
            int checks = 0;
            void Check(bool condition, string message)
            {
                if (!condition) throw new Exception(message);
                checks++;
            }
            JObject Json(BridgeResponse result) => JObject.Parse(Encoding.UTF8.GetString(result.Body));
            var record = new Entity { Index = 7, Version = 3 };
            var request = new BridgeRequest();
            var registry = new Registry();
            string Validate() => RequestHandlers.PmGroupValidate(request, record, out _, out _, out _);
            BridgeResponse Change(string action, bool preview = false) =>
                RequestHandlers.PmGroupChange(registry, registry, 5, record, action, preview, "new");

            Check(Validate() != null, "missing action");
            request.Query["action"] = "RemoveInternal";
            Check(Validate() != null, "caller cannot select a native method");
            request.Query["action"] = "remove";
            Check(RequestHandlers.PmGroupValidate(request, record, out _, out bool dry, out _) == null && dry,
                "no explicit commit means preview");
            foreach (string action in new[] { "remove", "ungroup", "rename", "stopWater" })
                Check((bool)Json(Change(action, true))["dryRun"] && registry.Writes == 0, "no side effects on preview");
            request.Query["dryRun"] = "no";
            Check(Validate() != null, "reject malformed dry run");
            request.Query["dryRun"] = "false";
            Check(Validate() != null, "group number alone cannot authorize a change");
            request.Query["record"] = "7:2";
            Check(Validate() != null, "reject reused entity index");
            request.Query["record"] = "7:3";
            Check(Validate() == null, "current record");
            request.Query["action"] = "rename";
            foreach (string name in new[] { " ", "a\nb", new string('x', 121) })
            {
                request.Query["name"] = name;
                Check(Validate() != null, "invalid group name");
            }
            request.Query["name"] = "new";
            Check(Validate() == null && (bool)Json(Change("rename"))["renamed"] && registry.CustomName == "new", "verify rename");
            request.Query.Remove("name");
            request.Query["action"] = "edit";
            Check(Validate() != null, "no empty regeneration");
            request.Query["seed"] = "4";
            Check(Validate() != null, "replacement requires explicit confirmation");
            request.Query["confirmReplace"] = "true";
            Check(Validate() == null, "confirmed regeneration with an exact record");
            request.Query["allowChanges"] = "yes";
            Check(Validate() != null, "reject malformed permission for additional changes");
            request.Query["allowChanges"] = "false";
            Check(Validate() == null, "replacement without additional changes");
            request.Query["seed"] = "4294967296";
            Check(Validate() != null, "unsigned seed overflow");
            request.Query["action"] = "remove";
            Check(Validate() != null, "reject mixed actions");
            Check((bool)Json(Change("remove"))["removalRequested"], "removal submitted");
            Check((bool)Json(Change("ungroup"))["ungroupRequested"], "ungroup submitted");
            Check((int)Json(Change("stopWater"))["waterSourcesStopped"] == 2, "stop only native sources");
            registry.HasWaterSources = false;
            Check(Change("stopWater").Status == 409 && registry.Writes == 4, "no source means no mutation");
            registry.Accept = false;
            registry.CustomName = "unchanged";
            Check(Change("rename").Status == 500, "unverified rename");
            Check(Change("remove").Status == 409 && Change("ungroup").Status == 409, "no false success");
            var status = Json(RequestHandlers.PmGroupJob(new Job()));
            Check((string)status["phase"] == "Applying" && (bool)status["active"] && (int)status["group"] == 5,
                "native phase and group");
            Check((int)status["errorCount"] == 1 && (int)status["errorPositions"][0]["z"] == 3, "error coordinates");
            var settings = RequestHandlers.PmGroupSettings(new Settings());
            Check(settings.Count == 2 && !settings.ContainsKey("internal"), "do not serialize native settings objects");
            Check(status["audit"].Type == JTokenType.Null, "an unfinished job can have no audit");
            var audit = new Audit();
            audit.Reasons.Add(new AuditRow { Reason = "anarchy", Count = 96 });
            var omissions = new AuditRow { Reason = "declutter", Count = 75 };
            omissions.ByKind.Add("object", 75);
            omissions.ByPrefab.Add("Furniture", 75);
            omissions.Positions.Add(new float3(float.NaN));
            for (int i = 0; i < 24; i++)
            {
                omissions.ByPrefab.Add(new string('x', 200) + i, i);
                omissions.Positions.Add(new float3(i));
            }
            audit.Reasons.Add(omissions);
            JToken result = Json(RequestHandlers.PmGroupJob(new Job { Audit = audit }))["audit"];
            Check((int)result["reasonCount"] == 2 && (bool)result["reasons"][0]["kept"]
                && !(bool)result["reasons"][1]["kept"], "separate kept collisions from omissions");
            JToken row = result["reasons"][1];
            Check((string)row["reason"] == "declutter" && (int)row["count"] == 75
                && (int)row["byKind"][0]["count"] == 75, "use native reason totals");
            Check((string)row["byPrefab"][0]["name"] == "Furniture" && ((JArray)row["byPrefab"]).Count == 5
                && ((string)row["byPrefab"][1]["name"]).Length == 128, "bound and sort native breakdowns");
            Check(((JArray)row["samplePositions"]).Count == 3 && (int)row["samplePositions"][0]["x"] == 0,
                "only bounded finite sample positions");
            var recordData = new ParkRecord();
            Check(RequestHandlers.PmStoredParkStats(recordData, 5) == null, "non-park group");
            recordData.Settings = recordData.ParkStats = recordData;
            var park = JObject.FromObject(RequestHandlers.PmStoredParkStats(recordData, 5));
            Check(!(bool)park["enabled"] && (bool)park["keepVanilla"] &&
                (int)park["overrides"]["attractiveness"] == 150 && (int)park["applied"]["attractiveness"] == 20,
                "stored numeric overrides are distinct from applied values and enabled state");
            Check((int)park["applied"]["companion"] == 1 && (int)park["applied"]["attractiveness.inGame"] == 19
                && park["applied"]["unknown"] == null && park["applied"]["coverageRange"] == null,
                "native effect markers only, no unrecognized or nonfinite values");
            return checks;
        }
    }
}
