using Colossal.Logging;
using Game;
using Game.Modding;
using Unity.Entities;

namespace UpgradeBridge
{
    public sealed class Mod : IMod
    {
        public const int Port = 8644;
        internal static ILog Log { get; private set; }
        private HttpServer m_Server;

        public void OnLoad(UpdateSystem updateSystem)
        {
            Log = LogManager.GetLogger(nameof(UpgradeBridge)).SetShowsErrorsInUI(false);
            Log.Info("UpgradeBridge loading...");

            updateSystem.UpdateAt<UpgradeToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<UpgradeDispatchSystem>(SystemUpdatePhase.MainLoop);

            var dispatcher = World.DefaultGameObjectInjectionWorld?.GetOrCreateSystemManaged<UpgradeDispatchSystem>();
            m_Server = new HttpServer(Port, dispatcher, Log);
            m_Server.Start();

            Log.Info($"UpgradeBridge listening on http://127.0.0.1:{Port}/");
        }

        public void OnDispose()
        {
            m_Server?.Dispose();
            m_Server = null;
            Log?.Info("UpgradeBridge disposed.");
        }
    }
}
