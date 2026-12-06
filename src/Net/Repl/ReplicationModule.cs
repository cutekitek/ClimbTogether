using System;
using UnityEngine.SceneManagement;

namespace ClimbTogether.Networking
{
    public sealed class ReplicationModule : CtModule
    {
        public override string Name => "Replication";
        public override int Order => -90;

        public override void Init()
        {
            try { if (Plugin.Instance != null) ReplConfig.Bind(Plugin.Instance.Config); }
            catch (Exception e) { CtLog.Warn("Replication config: " + e.Message); }

            Replicator.InitHandlers();
            NetSpawner.InitHandlers();
            JoinSync.InitHandlers();

            StaticIds.LevelForgotten += level =>
            {
                NetSpawner.DropQueuedForLevel(level);
                Replicator.DropPendingForLevel(level);
            };
            SceneManager.sceneUnloaded += scene =>
            {
                try { if (scene.name == NetScene.GameMain) Replicator.ResetScene(); }
                catch (Exception e) { CtLog.Error("Replicator.ResetScene", e); }
            };
        }

        public override void OnSessionStarted()
        {
            Replicator.OnSessionStarted();
            JoinSync.ResetSession();
        }

        public override void OnSessionEnded(string reason)
        {
            Replicator.OnSessionEnded();
            JoinSync.ResetSession();
        }

        public override void OnPeerLeft(NetPeerInfo peer)
        {
            if (peer != null) Replicator.OnPeerLeft(peer.Id);
        }
    }
}
