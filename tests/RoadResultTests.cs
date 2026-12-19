using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Net;
using Unity.Entities;
using Unity.Mathematics;
using RoadPart = CS2MCP.RequestHandlers.RoadPart;

namespace CS2MCP
{
    public static class RoadResultTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool ok, string what)
            {
                if (!ok) throw new Exception(what);
                checks++;
            }
            Entity Id(int index, int version = 1) => new Entity { Index = index, Version = version };
            float3 Point(float x, float z = -3720, float y = 408) => new float3(x, y, z);
            var course = NetUtils.StraightCurve(Point(-1208), Point(-1168));
            RoadPart Match(int index, Entity from, Entity to, float3 a, float3 b) =>
                RoadPart.Match(course, Id(index), new Edge { m_Start = from, m_End = to },
                    new Curve { m_Bezier = NetUtils.StraightCurve(a, b) });

            // A 40 m extension of the 56 m pedestrian street became one 96 m edge.
            var extension = Match(4, Id(1), Id(3), Point(-1264), Point(-1168));
            Check(extension.First && extension.Last && extension.From == Entity.Null && extension.To == Id(3),
                "consumed old junction, no invented start node");
            var merged = Match(5, Id(7), Id(6), Point(-1120), Point(-1264));
            Check(merged.First && merged.Last && merged.From == Entity.Null && merged.To == Entity.Null,
                "reversed merged road containing both endpoints");
            Check(RoadPart.FindPath(new List<RoadPart> { merged })[0].Id == Id(5), "return current merged edge ID");
            var first = Match(8, Id(1), Id(2), Point(-1208), Point(-1188));
            var last = Match(9, Id(3), Id(2), Point(-1168), Point(-1188));
            var branch = Match(10, Id(2), Id(4), Point(-1188), Point(-1182, -3719));
            var path = RoadPart.FindPath(new List<RoadPart> { last, branch, first });
            Check(path.Count == 2 && path[0] == first && path[1] == last, "ordered split road excludes branch");
            var disconnected = Match(11, Id(2, 2), Id(3), Point(-1188), Point(-1168));
            Check(RoadPart.FindPath(new List<RoadPart> { first, disconnected }) == null, "same index with stale version");
            Check(RoadPart.FindPath(new List<RoadPart> { first }) == null, "partial coverage");
            Check(RoadPart.FindPath(new List<RoadPart>()) == null, "no result");
            Check(Match(12, Id(4), Id(1), Point(-1264), Point(-1208)) == null, "adjacent continuation only");
            Check(Match(13, Id(4), Id(1), Point(-1208, -3712), Point(-1168, -3712)) == null, "parallel road");
            Check(Match(14, Id(4), Id(1), Point(-1188, -3690), Point(-1188, -3740)) == null, "crossing road");
            Check(Match(15, Id(4), Id(1), Point(-1208, -3720, 420), Point(-1168, -3720, 420)) == null, "overpass");

            var bend = new Bezier4x3(Point(-1208), Point(-1198, -3690), Point(-1178, -3690), Point(-1168));
            var curved = RoadPart.Match(bend, Id(16), new Edge { m_Start = Id(1), m_End = Id(3) },
                new Curve { m_Bezier = bend });
            Check(curved.First && curved.Last && curved.From == Id(1) && curved.To == Id(3), "curved road");
            Check(RoadPart.Match(bend, Id(17), new Edge { m_Start = Id(1), m_End = Id(3) },
                new Curve { m_Bezier = course }) == null, "shortcut missing the requested bend");
            return checks;
        }
    }
}
