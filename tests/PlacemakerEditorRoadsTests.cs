using System;
using System.Collections.Generic;

namespace CS2MCP
{
    public static class PlacemakerEditorRoadsTests
    {
        private sealed class Pick { public bool Ground; }
        private sealed class Tool
        {
            private List<Pick> _picks = new List<Pick>();
            public List<Pick> Picks => _picks;
            public int Changes, Commits;
            private void PicksChanged() => Changes++;
            private void Commit(string label, string coalesce, params object[] args)
            {
                if (label != "Placemaker.Intersection.Undo.Pick" || coalesce != null || args.Length != 0 || Changes != 1)
                    throw new Exception("expected one native pick undo step after shape refresh");
                Commits++;
            }
        }

        public static int Run()
        {
            int count = 0;
            void Check(bool valid, string message)
            {
                if (!valid) throw new Exception(message);
                count++;
            }
            var tool = new Tool();
            var previous = tool.Picks;
            var roads = new List<Pick> { new Pick(), new Pick { Ground = true }, new Pick() };
            var apply = RequestHandlers.PmPickCommit(tool, roads, 2);
            Check(tool.Picks == previous && tool.Changes == 0 && tool.Commits == 0, "preview is side effect free");
            bool Rejected(object target, int expected)
            {
                try { RequestHandlers.PmPickCommit(target, roads, expected); return false; }
                catch (InvalidOperationException) { return true; }
            }
            Check(Rejected(new object(), 2), "reject missing native methods");
            Check(Rejected(tool, 3), "generated exits do not count as real clicks");
            Check(Rejected(tool, 1), "reject unexpected real picks");
            apply();
            Check(tool.Changes == 1 && tool.Commits == 1, "one refresh and undo step");
            Check(tool.Picks.Count == 2 && tool.Picks[0] == roads[0] && tool.Picks[1] == roads[2], "preserve real pick order");
            Check(roads.Count == 3 && previous.Count == 0, "do not mutate the draft or former selection");
            return count;
        }
    }
}
