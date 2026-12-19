using System;

namespace CS2MCP
{
    public static class PlacemakerBuildingIdTests
    {
        public static int Run()
        {
            const string name = "PMDevabcde123";
            const string guid = "1234567890abcdef1234567890abcdef";
            string id = "BuildingPrefab/" + name + "/" + guid;
            int passed = 0;
            void Check(bool condition)
            {
                if (!condition) throw new Exception($"Bad saved ID check {passed}");
                passed++;
            }
            Check(RequestHandlers.PmGeneratedId(name, guid, id));
            Check(RequestHandlers.PmGeneratedId(name, guid.ToUpperInvariant(), id));
            Check(!RequestHandlers.PmGeneratedId(name, guid, id + "/"));
            Check(!RequestHandlers.PmGeneratedId(name, guid, id.Replace("BuildingPrefab", "NetPrefab")));
            Check(!RequestHandlers.PmGeneratedId("PMDev12345678", guid, id));
            Check(!RequestHandlers.PmGeneratedId("PMDevxxxxxx12", guid, id.Replace(name, "PMDevxxxxxx12")));
            Check(!RequestHandlers.PmGeneratedId(name, new string('0', 32), id.Replace(guid, new string('0', 32))));
            Check(!RequestHandlers.PmGeneratedId(name, null, id));
            Check(!RequestHandlers.PmGeneratedId(null, guid, id));
            return passed;
        }
    }
}
