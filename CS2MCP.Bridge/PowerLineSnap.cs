using Game.Net;
using Game.Prefabs;
using Unity.Entities;
using Voltage = Game.Prefabs.ElectricityConnection.Voltage;

namespace CS2MCP
{
    // Building terminals can be nodes with no connected edges. Rank them alongside
    // existing pylons, independently of the edge query and its iteration order.
    internal struct PowerLineSnap
    {
        private readonly NetData m_Line;
        private readonly float m_Radius;
        private float m_BestDistanceSq;
        private bool m_IsMarker;

        public Entity Node { get; private set; }

        public PowerLineSnap(NetData line, float radius)
        {
            m_Line = line;
            m_Radius = radius;
            m_BestDistanceSq = radius * radius;
            m_IsMarker = false;
            Node = Entity.Null;
        }

        public bool InRange(float distanceSq)
        {
            return m_Radius > 0f && distanceSq >= 0f && distanceSq <= m_BestDistanceSq;
        }

        public bool Compatible(NetData target, ElectricityConnectionData electricity)
        {
            // A road with a buried cable or a node with empty/wildcard layers
            // must not masquerade as a high-voltage terminal.
            return m_Line.m_RequiredLayers == Layer.PowerlineHigh
                && target.m_RequiredLayers == Layer.PowerlineHigh
                && electricity.m_Voltage == Voltage.High
                && NetUtils.CanConnect(m_Line, target);
        }

        public void Consider(Entity node, float distanceSq, NetData target, ElectricityConnectionData electricity, bool marker)
        {
            if (!InRange(distanceSq) || !Compatible(target, electricity))
            {
                return;
            }
            // Prefer the actual connection marker over a coincident loose pylon.
            if (Node != Entity.Null && distanceSq == m_BestDistanceSq
                && (marker != m_IsMarker ? !marker : node.Index >= Node.Index))
            {
                return;
            }
            Node = node;
            m_BestDistanceSq = distanceSq;
            m_IsMarker = marker;
        }
    }
}
