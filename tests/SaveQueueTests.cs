using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public static class SaveQueueTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string message)
            {
                if (!ok) throw new Exception(message);
                count++;
            }

            // Model the game's cap and exception handling without initializing Unity logging.
            bool busy = false;
            int swallowed = 0;
            async Task Enqueue(string name, Func<Task> work, int cap)
            {
                if (name != "SaveLoadGame" || cap != 1) throw new ArgumentException("incorrect save queue or cap");
                if (busy) return;
                busy = true;
                try { await work(); }
                catch { swallowed++; }
                finally { busy = false; }
            }

            BridgeResponse Save(Func<Task<bool>> operation)
            {
                var request = new BridgeRequest();
                RequestHandlers.CompleteSaveAsync(request, "test", Enqueue, operation).GetAwaiter().GetResult();
                return request.WaitForResponse(0);
            }

            var gate = new TaskCompletionSource<bool>();
            var manual = new BridgeRequest();
            Task pending = RequestHandlers.CompleteSaveAsync(manual, "test", Enqueue, () => gate.Task);
            Check(!pending.IsCompleted && manual.WaitForResponse(0) == null, "no premature success");
            bool autoStarted = false;
            Enqueue("SaveLoadGame", () => { autoStarted = true; return Task.CompletedTask; }, 1).GetAwaiter().GetResult();
            Check(!autoStarted, "imminent autosave cannot overlap a manual save");
            gate.SetResult(true);
            pending.GetAwaiter().GetResult();
            BridgeResponse response = manual.WaitForResponse(0);
            Check(response.Status == 200, "successful save");
            var payload = JObject.Parse(Encoding.UTF8.GetString(response.Body));
            Check((bool)payload["saved"] && !(bool)payload["saving"] && (string)payload["name"] == "test", "completed payload");

            var autoGate = new TaskCompletionSource<bool>();
            Task auto = Enqueue("SaveLoadGame", () => autoGate.Task, 1);
            int attempts = 0;
            response = Save(() => { attempts++; return Task.FromResult(true); });
            Check(response.Status == 409 && attempts == 0, "busy queue skips manual preview and save");
            autoGate.SetResult(true);
            auto.GetAwaiter().GetResult();
            Check(attempts == 0, "rejected save is never run later");
            Check(Save(() => Task.FromResult(false)).Status == 500, "false is a failure");
            Check(Save(() => Task.FromException<bool>(new IOException())).Status == 500, "async IO failure");
            Check(Save(() => throw new InvalidOperationException()).Status == 500, "synchronous preview failure");
            Check(swallowed == 0, "the bridge must handle exceptions inside the game callback");
            var rejected = new BridgeRequest();
            RequestHandlers.CompleteSaveAsync(rejected, "test", (_, _, _) => throw new InvalidOperationException(),
                () => Task.FromResult(true)).GetAwaiter().GetResult();
            Check(rejected.WaitForResponse(0)?.Status == 500, "queue failure completes the request");
            Check(Save(() => Task.FromResult(true)).Status == 200, "queue recovers after failure");
            return count;
        }
    }
}
