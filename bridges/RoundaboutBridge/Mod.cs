using Colossal.Logging;
using Game;
using Game.Modding;
using Unity.Entities;

namespace RoundaboutBridge
{
    public sealed class Mod : IMod
    {
        public const int Port = 8643;
        internal static ILog Log { get; private set; }
        private HttpServer m_Server;

        public void OnLoad(UpdateSystem updateSystem)
        {
            Log = LogManager.GetLogger(nameof(RoundaboutBridge)).SetShowsErrorsInUI(false);
            Log.Info("RoundaboutBridge loading...");

            updateSystem.UpdateAt<RoundaboutToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<RoundaboutDispatchSystem>(SystemUpdatePhase.MainLoop);

            var dispatcher = World.DefaultGameObjectInjectionWorld?.GetOrCreateSystemManaged<RoundaboutDispatchSystem>();
            m_Server = new HttpServer(Port, dispatcher, Log);
            m_Server.Start();

            Log.Info($"RoundaboutBridge listening on http://127.0.0.1:{Port}/");
        }

        public void OnDispose()
        {
            m_Server?.Dispose();
            m_Server = null;
            Log?.Info("RoundaboutBridge disposed.");
        }
    }
}
