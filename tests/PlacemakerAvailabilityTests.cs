using System;

namespace CS2MCP
{
    public static class PlacemakerAvailabilityTests
    {
        // Simulate references retained by Mono after a mod is disabled.
        private sealed class Catalog : Placemaker.Game.IAssetCatalog
        {
            public bool Ready { get; set; }
        }

        public static int Run()
        {
            int passed = 0;
            void Check(bool ok)
            {
                if (!ok) throw new Exception("Unexpected Placemaker availability at check " + (passed + 1));
                passed++;
            }
            var mod = typeof(Catalog).Assembly;
            bool Ready() => RequestHandlers.PlacemakerReady(mod);
            Check(!RequestHandlers.PlacemakerReady(null));
            Check(!RequestHandlers.PlacemakerReady(typeof(object).Assembly));
            Check(!Ready());
            try
            {
                var assets = new Catalog();
                Placemaker.Game.Services.Assets = assets;
                Placemaker.Game.Services.Groups = new object();
                Placemaker.Game.Services.Build = new object();
                Placemaker.Game.Tool.ToolRegistration.Settings = new object();
                Check(!Ready());
                assets.Ready = true;
                Check(Ready());
                Placemaker.Game.Services.Groups = null;
                Check(!Ready());
                Placemaker.Game.Services.Groups = new object();
                Placemaker.Game.Services.Build = null;
                Check(!Ready());
                Placemaker.Game.Services.Build = new object();
                Placemaker.Game.Tool.ToolRegistration.Settings = null;
                Check(!Ready());
            }
            finally
            {
                Placemaker.Game.Services.Assets = null;
                Placemaker.Game.Services.Build = null;
                Placemaker.Game.Services.Groups = null;
                Placemaker.Game.Tool.ToolRegistration.Settings = null;
            }
            Check(!Ready());
            Check(RequestHandlers.PmValidStep("0"));
            Check(RequestHandlers.PmValidStep("0/0/5"));
            foreach (string invalid in new[] { "", "1", "0/../0", "0/-1", "0/", "0/1/2/3/4/5/6" })
                Check(!RequestHandlers.PmValidStep(invalid));
            return passed;
        }
    }
}

// These stubs exist only in the offline test executable.
namespace Placemaker.Game
{
    public interface IAssetCatalog { bool Ready { get; } }
    public static class Services
    {
        public static IAssetCatalog Assets;
        public static object Build;
        public static object Groups;
    }
}

namespace Placemaker.Game.Tool
{
    public static class ToolRegistration
    {
        public static object Settings { get; set; }
    }
}
