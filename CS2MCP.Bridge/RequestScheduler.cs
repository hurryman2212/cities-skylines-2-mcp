using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace CS2MCP
{
    // Single consumer on UIUpdate. Long-running tool work must not prevent
    // status, cancellation, or other non-tool queries from being processed.
    internal sealed class RequestScheduler
    {
        private readonly ConcurrentQueue<BridgeRequest> m_Inputs = new ConcurrentQueue<BridgeRequest>();
        private readonly Queue<BridgeRequest> m_Builds = new Queue<BridgeRequest>();
        private int m_Count;

        internal static bool UsesTool(string path)
        {
            return (path.StartsWith("/build/", StringComparison.Ordinal)
                    && HttpBridgeServer.IsMutatingPath(path)
                    && path != "/build/grid/cancel" && path != "/build/grid")
                || path == "/transit/stops/place" || path == "/transit/routes/create"
                || path == "/transit/lines/create" || path == "/transit/lines/delete"
                || path == "/city/tiles/buy" || path == "/game/save"
                || path == "/game/new" || path == "/game/load";
        }

        public void Enqueue(BridgeRequest request)
        {
            if (Interlocked.Increment(ref m_Count) > 128)
            {
                Interlocked.Decrement(ref m_Count);
                request.Complete(BridgeResponse.Error(503, "bridge queue full; request was not submitted"));
                return;
            }
            m_Inputs.Enqueue(request);
        }

        private void Dispatch(BridgeRequest request, BridgeReadiness readiness, Action<BridgeRequest> handle)
        {
            Interlocked.Decrement(ref m_Count);
            if (!request.Claim()) return;
            if (!readiness.TryReady(out string mode, out int generation) || request.Generation != generation)
            {
                request.Complete(request.Path == "/state" ? HttpBridgeServer.LoadingState(mode)
                    : BridgeResponse.Error(503, "game changed or is not ready; request was not submitted"));
                return;
            }
            handle(request);
        }

        public void Pump(BridgeReadiness readiness, Func<bool> busy, Action<BridgeRequest> handle)
        {
            for (int i = 0; i < 64 && m_Inputs.TryDequeue(out BridgeRequest request); i++)
            {
                if (UsesTool(request.Path)) m_Builds.Enqueue(request);
                else Dispatch(request, readiness, handle);
            }
            while (m_Builds.Count > 0)
            {
                var next = m_Builds.Peek();
                bool valid = !next.Cancelled && readiness.TryReady(out _, out int gen) && next.Generation == gen;
                if (valid && busy()) break;
                Dispatch(m_Builds.Dequeue(), readiness, handle);
                if (valid) break;
            }
        }
    }
}
