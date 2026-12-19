using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static CS2MCP.RequestHandlers;

namespace CS2MCP
{
    public static class PlacemakerEditorTests
    {
        private sealed class Site
        {
            public int IgnoreGroup { get; set; }
        }

        private sealed class Tool
        {
            private int _editingGroup = 0, _siteShapeVersion = 1;
            private readonly Site _site = new Site();
            private readonly System.Collections.Generic.List<int> _hiddenByEdit = new System.Collections.Generic.List<int>();
            public bool Called, Fail;
            public bool Idle => _editingGroup == 0 && _site.IgnoreGroup == 0 && _hiddenByEdit.Count == 0;
            public void EditGroup(int id)
            {
                if (id != _editingGroup || _site.IgnoreGroup != id || _siteShapeVersion != -1)
                    throw new Exception("would change visibility");
                Called = true;
                if (Fail) throw new InvalidOperationException("failed");
            }
        }

        public static int Run()
        {
            int count = 0;
            void Check(bool condition, string label)
            {
                if (!condition) throw new Exception(label);
                count++;
            }
            void Reject(Action read, string label)
            {
                try { read(); }
                catch (Exception e) when (e is ArgumentException || e is JsonException || e is OverflowException)
                {
                    count++;
                    return;
                }
                throw new Exception("Accepted " + label);
            }
            EditorInput Parse(string body)
            {
                var input = new EditorInput();
                input.Parse(body);
                return input;
            }
            EditorInput Args(string fields) => Parse("{\"action\":\"test\",\"args\":{" + fields + "}}");
            var preview = Parse("{\"action\":\"open\"}");
            Check(preview.DryRun && !preview.Confirm && preview.Revision == null && preview.Args.Count == 0,
                "editor defaults to a read-only preview");
            preview.RequireConfirmation();
            preview.CheckKeys();
            Reject(() => Parse("{\"action\":\"primary\",\"dryRun\":false}").RequireConfirmation(), "unconfirmed permanent edit");
            var submit = Parse("{\"action\":\"primary\",\"dryRun\":false,\"confirm\":true,\"revision\":\"8/2/0/9\"}");
            submit.RequireConfirmation();
            Check(!submit.DryRun && submit.Confirm && submit.Revision == "8/2/0/9", "confirmed revision preserved");
            foreach (string body in new[]
            {
                null, "", "[]", "{}", "{\"action\":true}", "{\"action\":\"undo\",\"dryRun\":\"false\"}",
                "{\"action\":\"undo\",\"revision\":false}", "{\"action\":\"undo\",\"confirm\":1}",
                "{\"action\":\"undo\",\"args\":[]}", "{\"action\":\"undo\",\"arbitrary\":true}",
                "{\"action\":\"undo\",\"action\":\"redo\"}", "{\"action\":\"undo\"}{}",
                "{\"action\":\"brush\",\"args\":{\"size\":2,\"size\":4}}",
                "{\"action\":\"brush\",\"args\":{\"nested\":[[[[[[[[[[1]]]]]]]]]]}}",
                "{\"action\":\"" + new string('a', 65536) + "\"}",
            }) Reject(() => Parse(body), "malformed or oversized editor envelope");

            var brush = Args("\"shape\":\"square\",\"size\":1.5,\"angle\":-360,\"on\":false");
            Check(brush.Choice("shape", "round", "square") == "square" && brush.Number("size", 1, 100) == 1.5f
                && brush.Number("angle", -360, 360) == -360 && !brush.Flag("on", true), "native brush fields");
            brush.CheckKeys();
            var extra = Args("\"x\":1,\"z\":2,\"y\":100");
            extra.Position();
            Reject(extra.CheckKeys, "unexpected coordinate");
            var bounds = Args("\"x\":-7168,\"z\":7168").Position();
            Check(bounds.x == -7168 && bounds.y == 7168, "world position maps z to second coordinate");
            Reject(() => Args("\"x\":-7169,\"z\":0").Position(), "coordinates outside the map");
            Reject(() => Args("\"x\":0").Position(), "missing coordinate");
            Reject(() => Args("\"x\":NaN,\"z\":0").Position(), "non-finite coordinate");
            Reject(() => Args("\"group\":1.5").Integer("group", 1, int.MaxValue), "fractional group ID");
            Reject(() => Args("\"group\":2147483648").Integer("group", 1, int.MaxValue), "overflowing group ID");
            Reject(() => Args("\"size\":\"10\"").Number("size", 1, 100), "numeric string");
            Reject(() => Args("\"shape\":\"Square\"").Choice("shape", "square"), "unknown shape casing");
            Reject(() => Args("\"erase\":0").Flag("erase", false), "non-boolean erase");
            Reject(() => Args("\"name\":\"x\\ny\"").Text("name"), "control character");
            Reject(() => Args("\"name\":\"abc\"").Text("name", max: 2), "oversize ID");
            Reject(() => Args("\"name\":\"  \"").Text("name"), "empty required text");
            Check(Args("").Step() == "0" && !Args("").Flag("erase", false), "optional defaults");
            Check(Args("\"path\":\"0/12/3/4/5/999\"").Step() == "0/12/3/4/5/999", "maximum nested layer depth");
            foreach (string path in new[] { "", "1", "0//2", "0/../1", "0/1000", "0/1/2/3/4/5/6" })
                Reject(() => Args("\"path\":\"" + path + "\"").Step(), "invalid layer path");

            Check(!EditorRules(null) && !EditorRules(new JObject()), "no empty rule updates");
            foreach (string flag in new[] { "roads", "paths", "bikes", "tracks", "water", "buildings", "lots",
                "builds", "stayInBlock", "anything", "drawClip", "zoned", "allZoned", "emptyZones" })
                Check(EditorRules(new JObject { [flag] = false }) && !EditorRules(new JObject { [flag] = 1 }),
                    "boolean rule " + flag);
            foreach (var (id, min, max) in new[] { ("gap", 0, 40), ("reach", 20, 1500), ("snap", 0, 20),
                ("smoothing", 0, 6), ("zoning", 0, 3) })
            {
                bool Allowed(double value) => EditorRules(new JObject { [id] = value });
                Check(Allowed(min) && Allowed(max) && !Allowed(min - 0.1) && !Allowed(max + 0.1)
                    && !Allowed(double.NaN) && !Allowed(double.PositiveInfinity), "bounded " + id);
                Check(Allowed(min + 0.5) == (id != "smoothing" && id != "zoning"), "integrality of " + id);
            }
            Check(EditorRules(JObject.Parse("{'roads':false,'walls':{'roads':true,'water':false,'zoned':true},'gap':0.25}")),
                "partial nested wall changes");
            foreach (string bad in new[] { "{'walls':{}}", "{'walls':true}", "{'walls':{'roads':1}}",
                "{'walls':{'buildings':true}}", "{'gap':0,'arbitrary':true}", "{'gap':'2'}" })
                Check(!EditorRules(JObject.Parse(bad)), "reject " + bad);
            var tool = new Tool();
            var apply = EditorVisibleGroup(tool, 2);
            Check(tool.Idle && !tool.Called, "dry run leaves the exclusion untouched");
            apply();
            Check(tool.Called && !tool.Idle, "original group stays visible during editing");
            try { EditorVisibleGroup(tool, 1); throw new Exception("nested edit accepted"); }
            catch (InvalidOperationException) { count++; }
            tool = new Tool { Fail = true };
            try { EditorVisibleGroup(tool, 3)(); throw new Exception("lost failure"); }
            catch (System.Reflection.TargetInvocationException) { Check(tool.Idle && tool.Called, "edit failure restores exclusion"); }
            return count;
        }
    }
}
