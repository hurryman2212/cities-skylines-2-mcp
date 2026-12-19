using System;
using Game.SceneFlow;
using Colossal.Serialization.Entities;
using Game;
using Game.Simulation;
using UnityEngine.Scripting;

namespace CS2MCP
{
    /// <summary>
    /// ECS system that owns the localhost bridge server. Requests arrive on
    /// listener threads, get queued here, and are executed in OnUpdate on the
    /// simulation main thread (the only place ECS access is safe).
    /// Registered at SystemUpdatePhase.UIUpdate so it keeps running while paused.
    /// </summary>
    public sealed partial class BridgeSystem : GameSystemBase
    {
        public const int DefaultPort = 8642;

        public static BridgeSystem Instance { get; private set; }

        private HttpBridgeServer m_Server;
        private RequestHandlers m_Handlers;
        private SimulationSystem m_SimulationSystem;
        private uint m_FrameIndexAtLoad;
        private readonly RequestScheduler m_Pending = new RequestScheduler();
        private readonly BridgeReadiness m_Readiness = new BridgeReadiness();

        /// <summary>
        /// False until the simulation has advanced at least one frame after the
        /// current save finished loading. While false, unlock replay (Locked
        /// component removal, tax parameter unlocks...) may not have run yet,
        /// so lock states read from ECS can be stale.
        /// </summary>
        public bool SimulationHasTickedSinceLoad { get; private set; } = true;

        /// <summary>Frame at which the simulation auto-pauses (0 = disabled).</summary>
        public uint AutoPauseTargetFrame { get; private set; }

        public void SetAutoPause(uint targetFrame, bool dismissPopups = false)
        {
            AutoPauseTargetFrame = targetFrame;
            RunDismissesPopups = targetFrame != 0 && dismissPopups;
        }

        /// <summary>
        /// When true, blocking popups (milestone / signature unlock dialogs) are closed
        /// automatically whenever they appear, so they never hold the simulation paused.
        /// </summary>
        public bool AutoDismissPopups { get; set; }

        /// <summary>Dismiss blocking popups only while the current timed run is active.</summary>
        public bool RunDismissesPopups { get; private set; }

        private int m_PopupCheckCountdown;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            m_Handlers = new RequestHandlers(this);
            m_SimulationSystem = base.World.GetOrCreateSystemManaged<SimulationSystem>();

            int port = DefaultPort;
            string envPort = Environment.GetEnvironmentVariable("CS2MCP_PORT");
            if (!string.IsNullOrEmpty(envPort) && int.TryParse(envPort, out int parsed) && parsed > 0 && parsed < 65536)
            {
                port = parsed;
            }

            m_Server = new HttpBridgeServer(port, m_Pending.Enqueue, m_Readiness);
            try
            {
                m_Server.Start();
                Mod.Log.Info($"bridge listening on http://127.0.0.1:{port}");
            }
            catch (Exception e)
            {
                Mod.Log.Error(e, $"failed to start bridge server on port {port}");
                m_Server = null;
            }
        }

        [Preserve]
        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            m_Readiness.Publish(mode.ToString(), true, true);
            base.OnGamePreload(purpose, mode);
        }

        [Preserve]
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            m_FrameIndexAtLoad = m_SimulationSystem.frameIndex;
            SimulationHasTickedSinceLoad = false;
        }

        [Preserve]
        protected override void OnUpdate()
        {
            GameManager manager = GameManager.instance;
            m_Readiness.Publish(manager == null ? "Unknown" : manager.gameMode.ToString(),
                manager == null || manager.isGameLoading);
            if (!SimulationHasTickedSinceLoad && m_SimulationSystem.frameIndex != m_FrameIndexAtLoad)
            {
                SimulationHasTickedSinceLoad = true;
            }
            if (AutoPauseTargetFrame != 0 && m_SimulationSystem.frameIndex >= AutoPauseTargetFrame)
            {
                m_SimulationSystem.selectedSpeed = 0f;
                AutoPauseTargetFrame = 0;
                RunDismissesPopups = false;
                Mod.Log.Info("timed run finished, simulation auto-paused");
            }
            if ((AutoDismissPopups || RunDismissesPopups) && --m_PopupCheckCountdown <= 0)
            {
                m_PopupCheckCountdown = 15;
                try
                {
                    int closed = m_Handlers.DismissBlockingPopups();
                    if (closed > 0)
                    {
                        Mod.Log.Info($"auto-dismissed {closed} blocking popup(s)");
                    }
                }
                catch (Exception e)
                {
                    Mod.Log.Warn($"auto-dismiss failed: {e.Message}");
                    AutoDismissPopups = false;
                    RunDismissesPopups = false;
                }
            }
            m_Pending.Pump(m_Readiness, m_Handlers.GridToolsBusy, Dispatch);
        }

        private void Dispatch(BridgeRequest request)
        {
            try
            {
                // Asynchronous handlers complete the request after a tool update.
                var response = m_Handlers.Handle(request);
                if (response != null) request.Complete(response);
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"error handling {request.Method} {request.Path}: {e}");
                request.Complete(BridgeResponse.Error(500, $"{e.GetType().Name}: {e.Message}"));
            }
        }

        public void StopServer()
        {
            m_Server?.Stop();
            m_Server = null;
        }

        [Preserve]
        protected override void OnDestroy()
        {
            StopServer();
            if (Instance == this)
            {
                Instance = null;
            }
            base.OnDestroy();
        }
    }
}
