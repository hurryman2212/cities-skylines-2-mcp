using System;
using System.Collections.Generic;
using Game.Net;
using Game.Prefabs;
using Unity.Entities;
using Voltage = Game.Prefabs.ElectricityConnection.Voltage;

namespace CS2MCP
{
    public static class PowerLineSnapTests
    {
        // Exercise the selection rules against the game's actual layer definitions
        // without a running simulation, EntityManager, save or installed bridge.
        public static int Run()
        {
            int checks = 0;
            Action<bool, string> check = (condition, message) =>
            {
                if (!condition) throw new Exception(message);
                checks++;
            };
            var line = new NetData { m_RequiredLayers = Layer.PowerlineHigh, m_ConnectLayers = Layer.PowerlineHigh };
            var low = new NetData { m_RequiredLayers = Layer.PowerlineLow, m_ConnectLayers = Layer.PowerlineLow };
            var highPower = new ElectricityConnectionData { m_Voltage = Voltage.High };
            var lowPower = new ElectricityConnectionData { m_Voltage = Voltage.Low };
            var terminal = new Entity { Index = 42, Version = 8 };
            var pylon = new Entity { Index = 12, Version = 3 };
            var selection = new PowerLineSnap(line, 8f);
            selection.Consider(terminal, 65f, line, highPower, true);
            check(selection.Node == Entity.Null, "do not snap outside the requested radius");
            selection.Consider(terminal, 64f, line, highPower, true);
            check(selection.Node == terminal, "isolated transformer terminal exactly at the snap radius");
            selection.Consider(pylon, 25f, line, highPower, false);
            check(selection.Node == pylon, "nearer compatible pylon wins");
            selection.Consider(terminal, 36f, line, highPower, true);
            check(selection.Node == pylon, "farther marker cannot override the nearest node");
            selection.Consider(terminal, 25f, line, highPower, true);
            check(selection.Node == terminal, "coincident connection marker wins over a pylon");
            selection.Consider(pylon, 25f, line, highPower, false);
            check(selection.Node == terminal, "marker priority is independent of query order");

            var wrongLayer = new NetData { m_RequiredLayers = Layer.Road, m_ConnectLayers = Layer.All };
            selection.Consider(pylon, 0f, wrongLayer, highPower, false);
            check(selection.Node == terminal, "never snap to a closer unrelated network");
            check(!selection.Compatible(low, lowPower), "low-voltage line is incompatible");
            check(!selection.Compatible(line, lowPower), "a low-voltage component overrides a misleading layer");
            check(!selection.Compatible(line, new ElectricityConnectionData { m_Voltage = Voltage.Invalid }),
                "reject unknown voltage");
            check(!selection.Compatible(default(NetData), highPower), "empty required layer does not match");
            check(!new PowerLineSnap(low, 8f).Compatible(line, highPower), "high voltage selection is opt-in");
            check(!new PowerLineSnap(line, 0f).InRange(0f), "snap=0 never catches a coincident node");
            check(!selection.InRange(float.NaN), "non-finite distance cannot win");

            var far = new Entity { Index = 83, Version = 2 };
            var stale = new Entity { Index = terminal.Index, Version = terminal.Version - 1 };
            var edges = new List<Entity> { terminal, pylon };
            check(BridgeRoadToolSystem.HasPowerLinePath(edges, terminal, pylon), "one edge reaches an orphan terminal");
            check(!BridgeRoadToolSystem.HasPowerLinePath(edges, stale, pylon), "stale terminal version cannot verify");
            check(!BridgeRoadToolSystem.HasPowerLinePath(edges, Entity.Null, pylon), "missing endpoint cannot verify");
            edges.Add(far);
            edges.Add(stale);
            check(!BridgeRoadToolSystem.HasPowerLinePath(edges, terminal, far), "disconnected segments cannot verify");
            edges[3] = pylon;
            check(BridgeRoadToolSystem.HasPowerLinePath(edges, far, terminal), "reverse order and mixed segment directions");
            return checks;
        }
    }
}
