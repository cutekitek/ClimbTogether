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
            try { ReplConfig.Bind(); }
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
                try { if (NetScene.IsGameplayName(scene.name)) Replicator.ResetScene(); }
                catch (Exception e) { CtLog.Error("Replicator.ResetScene", e); }
            };
            SceneManager.sceneLoaded += (scene, mode) =>
            {
                if (mode != LoadSceneMode.Single || scene.name == NetScene.GameMain) return;
                try { Replicator.ResetScene(); }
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

        public override void OnPeerLeftRun(NetPeerInfo peer)
        {
            if (peer != null) Replicator.OnPeerLeftRun(peer.Id);
        }

        public override void OnPeerLeft(NetPeerInfo peer)
        {
            if (peer != null) Replicator.OnPeerLeft(peer.Id);
        }
    }
}
