using System;
using System.Diagnostics;
using System.Threading;

namespace CS2MCP
{
    // Unity is only inspected on its own thread. A stalled UIUpdate stops being
    // considered ready, even when GameManager.isGameLoading is already false.
    public sealed class BridgeReadiness
    {
        private sealed class Frame
        {
            public readonly string Mode;
            public readonly bool Loading;
            public readonly long Time;
            public readonly int Generation;
            public Frame(string mode, bool loading, int generation, long time)
            {
                Mode = mode;
                Loading = loading;
                Generation = generation;
                Time = time;
            }
        }

        private Frame m_Current = new Frame("Unknown", true, 0, 0);
        private readonly Func<long> m_Now;
        public BridgeReadiness() : this(Stopwatch.GetTimestamp) { }
        internal BridgeReadiness(Func<long> now) { m_Now = now; }

        public void Publish(string mode, bool loading, bool newWorld = false)
        {
            Frame prior = Volatile.Read(ref m_Current);
            bool blocked = loading || (mode != "Game" && mode != "MainMenu" && mode != "Editor");
            int generation = prior.Generation + (newWorld || (!prior.Loading && (blocked || prior.Mode != mode)) ? 1 : 0);
            Volatile.Write(ref m_Current, new Frame(mode, blocked, generation, m_Now()));
        }

        public bool TryReady(out string mode, out int generation)
        {
            Frame current = Volatile.Read(ref m_Current);
            mode = current.Mode;
            generation = current.Generation;
            return !current.Loading && m_Now() - current.Time <= 2 * Stopwatch.Frequency;
        }
    }
}
