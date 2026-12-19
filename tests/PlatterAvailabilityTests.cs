using System;
using System.Collections.Generic;

namespace CS2MCP
{
    public static class PlatterAvailabilityTests
    {
        public sealed class Settings
        {
            public Dictionary<string, object> Values = new Dictionary<string, object>();
        }

        public sealed class Step
        {
            public bool Enabled = true;
            public string Layer = "zoning";
            public Settings Settings = new Settings();
            public List<Step> Children = new List<Step>();
            public Dictionary<string, Step> RegionOverrides = new Dictionary<string, Step>();
        }

        public static int Run()
        {
            int checks = 0;
            void Check(bool value)
            {
                if (!value) throw new Exception("Platter availability check " + checks);
                checks++;
            }
            var mod = new Platter.PlatterMod();
            var assembly = mod.GetType().Assembly;
            try
            {
                Check(!RequestHandlers.PlatterInstance(null));
                Check(!RequestHandlers.PlatterInstance(mod));
                Platter.PlatterMod.Instance = mod;
                Check(RequestHandlers.PlatterInstance(mod));
                Check(!RequestHandlers.PlatterInstance(new Platter.PlatterMod()));
                Check(!RequestHandlers.PlatterLotsReady(assembly, assembly));
                Placemaker.Core.Layers.Types.Platter.PlatterLots.Installed = true;
                Check(RequestHandlers.PlatterLotsReady(assembly, assembly));
                Check(!RequestHandlers.PlatterLotsReady(assembly, null));
                Check(!RequestHandlers.PlatterLotsReady(null, assembly));
                Check(!RequestHandlers.PlatterLotsReady(typeof(object).Assembly, assembly));
                Platter.PlatterMod.Instance = null;
                Check(!RequestHandlers.PlatterInstance(mod));
            }
            finally
            {
                Platter.PlatterMod.Instance = null;
                Placemaker.Core.Layers.Types.Platter.PlatterLots.Installed = false;
            }

            var root = new Step();
            Check(!RequestHandlers.PmNeedsPlatter(root));
            root.Settings.Values["usePlatter"] = false;
            Check(!RequestHandlers.PmNeedsPlatter(root));
            var child = new Step { Layer = "platter" };
            root.Children.Add(child);
            Check(RequestHandlers.PmNeedsPlatter(root));
            child.Enabled = false;
            Check(!RequestHandlers.PmNeedsPlatter(root));
            root.RegionOverrides["park"] = new Step();
            root.RegionOverrides["park"].Settings.Values["usePlatter"] = true;
            Check(RequestHandlers.PmNeedsPlatter(root));
            Check(RequestHandlers.PlatterControl("usePlatter"));
            Check(RequestHandlers.PlatterControl("platterSpacing"));
            Check(!RequestHandlers.PlatterControl("zoneA"));
            return checks;
        }
    }
}

namespace Platter
{
    public sealed class PlatterMod
    {
        public static PlatterMod Instance { get; set; }
    }
}

namespace Placemaker.Core.Layers.Types.Platter
{
    public static class PlatterLots
    {
        public static bool Installed;
    }
}
