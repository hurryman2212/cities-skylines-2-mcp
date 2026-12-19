using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace CS2MCP
{
    public static class BridgeQueueTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string message)
            {
                if (!ok) throw new Exception(message);
                count++;
            }

            long now = 0;
            var frames = new BridgeReadiness(() => now);
            Check(!frames.TryReady(out _, out _), "no UI update yet");
            frames.Publish("Other", false);
            Check(!frames.TryReady(out _, out _), "bootstrap reports Other even after isGameLoading resets");
            frames.Publish("MainMenu", false);
            Check(frames.TryReady(out _, out _), "menu can answer queries");
            frames.Publish("Game", true);
            Check(!frames.TryReady(out _, out _), "city is still loading");
            frames.Publish("Game", false);
            Check(frames.TryReady(out _, out int gen), "gameplay is ready even when paused");
            now += 3 * Stopwatch.Frequency;
            Check(!frames.TryReady(out _, out _), "the simulation stopped servicing requests");
            frames.Publish("Game", false);

            var scheduler = new RequestScheduler();
            var seen = new List<string>();
            void Record(BridgeRequest r) { seen.Add(r.Path); r.Complete(new BridgeResponse()); }
            BridgeRequest Add(string path)
            {
                var request = new BridgeRequest { Path = path, Generation = gen };
                scheduler.Enqueue(request);
                return request;
            }

            var first = Add("/build/prop");
            var second = Add("/build/road/connect");
            var status = Add("/build/tools/status");
            Add("/build/grid/cancel");
            scheduler.Pump(frames, () => true, Record);
            Check(seen.Count == 2 && status.WaitForResponse(0)?.Status == 200, "status and cancel bypass busy tools");
            scheduler.Pump(frames, () => false, Record);
            Check(seen.Count == 3 && seen[2] == first.Path, "submit only one tool per frame");
            Check(!first.CancelQueued(), "cannot cancel a claimed operation");
            scheduler.Pump(frames, () => true, Record);
            Check(second.WaitForResponse(0) == null, "wait through Finish");
            scheduler.Pump(frames, () => false, Record);
            Check(seen.Count == 4 && seen[3] == second.Path, "resume in FIFO order");

            var expired = Add("/build/demolish");
            scheduler.Pump(frames, () => true, Record);
            Check(expired.CancelQueued(), "expired action was not started");
            scheduler.Pump(frames, () => false, Record);
            Check(seen.Count == 4, "no late demolition");
            var stale = Add("/build/parks/delete");
            frames.Publish("Game", true, true);
            frames.Publish("Game", false);
            scheduler.Pump(frames, () => false, Record);
            Check(stale.WaitForResponse(0)?.Status == 503 && seen.Count == 4, "do not edit a different city");
            frames.TryReady(out _, out gen);
            Add("/build/road");
            Add("/game/save");
            Add("/game/load");
            scheduler.Pump(frames, () => false, Record);
            scheduler.Pump(frames, () => true, Record);
            Check(seen.Count == 5 && seen[4] == "/build/road", "saving or loading must not interrupt construction");
            scheduler.Pump(frames, () => false, Record);
            scheduler.Pump(frames, () => false, Record);
            Check(seen[5] == "/game/save" && seen[6] == "/game/load", "save and load respect submission order");
            return count;
        }
    }
}
