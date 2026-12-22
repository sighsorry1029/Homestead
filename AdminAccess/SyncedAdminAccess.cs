using ServerSync;

namespace ValheimAdminAccess
{
    // Local UI only. A remote command must still be authorized by the server.
    internal static class SyncedAdminAccess
    {
        internal static bool IsLocalAdminOrHost(ConfigSync sync)
        {
            ZNet network = ZNet.instance;
            if (network == null) return false;
            if (network.IsServer()) return !network.IsDedicated();

            // ConfigSync.IsAdmin is also true for an unsynchronized source of truth.
            if (ZNet.GetConnectionStatus() != ZNet.ConnectionStatus.Connected ||
                sync == null || !HasRemoteGrant(sync))
                return false;

            ZNetPeer peer = network.GetServerPeer();
            return peer != null && peer.m_server && peer.IsReady() && peer.m_rpc != null &&
                   peer.m_rpc.IsConnected();
        }

        private static bool HasRemoteGrant(ConfigSync sync) =>
            sync.InitialSyncDone && !sync.IsSourceOfTruth && sync.IsAdmin;
    }
}
