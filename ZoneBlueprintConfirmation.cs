using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Survey = Homestead.BlueprintPieceSupport.Survey;

namespace Homestead;

// Server authorization is separate from the client's existing build/rollback transaction.
internal static class ZoneBlueprintConfirmation
{
    private const string RequestRpc = "sighsorry.Homestead_ConfirmPermit";
    private const string ResponseRpc = "sighsorry.Homestead_ConfirmPermitResponse";
    private const string BuildRpc = "sighsorry.Homestead_BuildStages";
    private const string BuiltRpc = "sighsorry.Homestead_StagesResult";
    private const float ServerTimeout = 60f;
    private const float ClientTimeout = 10f;
    private static readonly ZoneRpcRegistrar Registrar = new();
    private static readonly Dictionary<ZDOID, ServerPermit> Permits = new();
    private static Permit? _active;
    internal static bool HasActivePermit => _active != null;
    private static float _nextSweep;

    internal sealed class Permit
    {
        internal ZDOID Chest;
        internal string Token = Guid.NewGuid().ToString("N");
        internal int Sequence;
        internal float SentAt;
        internal float ValidUntil;
        internal float NextRenew;
        internal bool Answered;
        internal bool Denied;
        internal long Creator;
        internal string CreatorName = "";
        internal int CreatorPlatformIndex = -1;
        internal int InitialRevision;
        internal int Built = -1;
        internal int SettledRevision;
        internal bool Finished;
        internal bool AwaitingSettlement;
        internal bool IsValid => _active == this && !Denied && Time.realtimeSinceStartup < ValidUntil &&
            ZNet.instance != null && (ZNet.instance.IsServer() || ZNet.GetConnectionStatus() == ZNet.ConnectionStatus.Connected);
    }

    private sealed class ServerPermit
    {
        internal long Sender;
        internal string Token = "";
        internal float Expires;
        internal bool Committed;
        internal int InitialRevision;
        internal bool Building;
        internal byte[]? Result;
    }

    internal static void Update()
    {
        Registrar.EnsureRegistered(rpc =>
        {
            rpc.Register<ZPackage>(RequestRpc, ReceiveRequest);
            rpc.Register<ZPackage>(ResponseRpc, ReceiveResponse);
            rpc.Register<ZPackage>(BuildRpc, ReceiveBuild);
            rpc.Register<ZPackage>(BuiltRpc, ReceiveBuilt);
        });
        float now = Time.realtimeSinceStartup;
        if (_active is { Answered: true, Denied: false } permit && permit.IsValid && now >= permit.NextRenew)
            Send(permit, 1);
        if (ZNet.instance != null && ZNet.instance.IsServer() && now >= _nextSweep)
        {
            _nextSweep = now + 5f;
            List<ZDOID>? expired = null;
            foreach (var pair in Permits)
                if (ZDOMan.instance?.GetZDO(pair.Key) == null || (!pair.Value.Committed && now >= pair.Value.Expires))
                    (expired ??= new()).Add(pair.Key);
            if (expired != null) foreach (ZDOID id in expired) Permits.Remove(id);
        }
    }

    internal static void Reset()
    {
        if (_active != null) _active.Denied = true;
        _active = null;
        Permits.Clear();
    }

    internal static Permit? Begin(ZDO chest)
    {
        if (_active != null || ZNet.instance == null || ZRoutedRpc.instance == null) return null;
        Update();
        Permit permit = new() { Chest = chest.m_uid, InitialRevision = chest.GetInt(ZoneBlueprintPlanAnchor.RevisionKey) };
        _active = permit;
        Send(permit, 0);
        return permit;
    }

    internal static void End(Permit permit, bool committed)
    {
        if (_active != permit) return;
        Send(permit, committed ? 3 : 2);
        _active = null;
        permit.Denied = true;
    }

    private static void Send(Permit permit, int action)
    {
        if (ZRoutedRpc.instance == null || ZNet.instance == null) return;
        permit.Sequence++;
        // One outstanding renewal: slow replies must not be perpetually superseded.
        if (action < 2) permit.Answered = false;
        permit.SentAt = Time.realtimeSinceStartup;
        permit.NextRenew = permit.SentAt + 2f;
        ZPackage package = new();
        package.Write(action);
        package.Write(permit.Chest);
        package.Write(permit.Token);
        package.Write(permit.Sequence);
        package.Write(permit.InitialRevision);
        if (ZNet.instance.IsServer()) { package.SetPos(0); ReceiveRequest(0L, package); }
        else ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.instance.GetServerPeerID(), RequestRpc, package);
    }

    private static void ReceiveRequest(long sender, ZPackage package)
    {
        if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
        try
        {
            int action = package.ReadInt();
            ZDOID id = package.ReadZDOID();
            string token = package.ReadString();
            int sequence = package.ReadInt();
            if (token.Length != 32 || action < 0 || action > 3) return;
            Permits.TryGetValue(id, out ServerPermit? held);
            if (action >= 2)
            {
                if (held != null && held.Sender == sender && held.Token == token)
                {
                    // Keep a committed reservation until the replicated chest disappears:
                    // its confirmed ZDO update can arrive after this RPC.
                    if (action == 3) held.Committed = true;
                    else if (!held.Committed) Permits.Remove(id);
                }
                return;
            }
            long playerId;
            Vector3 position;
            bool authenticated;
            if (sender == 0L)
            {
                playerId = Player.m_localPlayer?.GetPlayerID() ?? 0L;
                position = Player.m_localPlayer ? Player.m_localPlayer.transform.position : Vector3.zero;
                authenticated = playerId != 0L;
            }
            else authenticated = ZoneBlueprintPlanRpc.TryResolveRequester(sender, out playerId, out position, out _);
            ZDO? chest = ZDOMan.instance?.GetZDO(id);
            bool allowed = authenticated && chest != null && chest.IsValid() &&
                chest.GetPrefab() == ZoneBlueprintPlanChestPrefab.PrefabHash &&
                !chest.GetBool("hs_plan_confirmed", false) &&
                playerId != 0L &&
                (chest.GetPosition() - position).sqrMagnitude <= 512f * 512f;
            float now = Time.realtimeSinceStartup;
            if (allowed)
            {
                bool matching = held != null && held.Sender == sender && held.Token == token;
                allowed = action == 1
                    ? matching && !held!.Committed && now < held.Expires
                    : held == null || (!held.Committed && now >= held.Expires) || matching && !held.Committed;
                if (action == 0)
                {
                    int expected = package.GetPos() < package.Size() ? package.ReadInt() : 0;
                    allowed &= chest!.GetInt(ZoneBlueprintPlanAnchor.RevisionKey) == expected;
                }
                if (allowed)
                {
                    if (!matching) Permits[id] = held = new ServerPermit
                    {
                        Sender = sender, Token = token, InitialRevision = chest!.GetInt(ZoneBlueprintPlanAnchor.RevisionKey)
                    };
                    held!.Expires = now + ServerTimeout;
                }
            }
            ZPackage response = new();
            response.Write(token);
            response.Write(sequence);
            response.Write(allowed);
            long creator = chest?.GetLong(ZDOVars.s_creator, 0L) ?? 0L;
            response.Write(creator != 0L ? creator : playerId);
            response.Write(chest?.GetString(ZDOVars.s_creatorName, "") ?? "");
            response.Write(chest?.GetInt(ZDOVars.s_creatorIndex, -1) ?? -1);
            if (sender == 0L) { response.SetPos(0); ReceiveResponse(0L, response); }
            else ZRoutedRpc.instance.InvokeRoutedRPC(sender, ResponseRpc, response);
        }
        catch (Exception ex) { HomesteadPlugin.HomesteadLogger.LogWarning($"Invalid blueprint confirmation request: {ex.Message}"); }
    }

    internal static bool IsSettling(ZDOID id) => _active is { AwaitingSettlement: true } permit && permit.Chest == id;

    // While the server is checking the settled ledger, keep the plan chest and its
    // physical inventory at exactly the owner and revision submitted by the client.
    internal static bool IsSettling(Component? component)
    {
        if (_active is not { AwaitingSettlement: true } || !component) return false;
        ZNetView? view = component.GetComponent<ZNetView>();
        return view && view.IsValid() && IsSettling(view.GetZDO().m_uid);
    }

    private static bool HasEmptyPhysicalInventory(ZDO state)
    {
        byte[]? bytes = state.GetByteArray(ZDOVars.s_items);
        if (bytes == null || bytes.Length == 0) return false;
        try
        {
            ZPackage inventory = new(bytes);
            return inventory.ReadInt() == 110 && inventory.ReadUShort() == 0 && inventory.GetPos() == inventory.Size();
        }
        catch { return false; }
    }

    [HarmonyPatch]
    private static class SettlementGuards
    {
        [HarmonyPatch(typeof(ZDO), nameof(ZDO.SetOwner)), HarmonyPrefix]
        private static bool OwnerChange(ZDO __instance) => !IsSettling(__instance.m_uid);

        [HarmonyPatch(typeof(ZNetView), nameof(ZNetView.IsOwner)), HarmonyPostfix]
        private static void OwnerView(ZNetView __instance, ref bool __result)
        {
            if (__result && _active is { AwaitingSettlement: true } && __instance.GetZDO() is { } state &&
                IsSettling(state.m_uid)) __result = false;
        }

        [HarmonyPatch(typeof(Container), "Load"), HarmonyPrefix]
        private static bool LoadGuard(Container __instance) => !IsSettling(__instance);
        [HarmonyPatch(typeof(Container), "Save"), HarmonyPrefix]
        private static bool SaveGuard(Container __instance) => !IsSettling(__instance);
        [HarmonyPatch(typeof(Container), "RPC_RequestOpen"), HarmonyPrefix]
        private static bool OpenGuard(Container __instance) => !IsSettling(__instance);
        [HarmonyPatch(typeof(Container), "RPC_RequestStack"), HarmonyPrefix]
        private static bool StackGuard(Container __instance) => !IsSettling(__instance);
        [HarmonyPatch(typeof(Container), "RPC_RequestTakeAll"), HarmonyPrefix]
        private static bool TakeGuard(Container __instance) => !IsSettling(__instance);
        [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.Destroy)), HarmonyPrefix]
        private static bool DestroyGuard(GameObject go) =>
            _active is not { AwaitingSettlement: true } || !go ||
            go.GetComponent<ZNetView>()?.GetZDO() is not { } state || !IsSettling(state.m_uid);
    }

    internal const int MaxDeferredStations = 128;
    // Negative lengths are invalid for a terrain mask. A finish request carries only the digest.
    private const int FinishRemaining = -1;

    internal static byte[] MakeRequest(Permit permit, ZDO chest, string selectionId, Survey? survey,
        IEnumerable<int> deferredStations)
    {
        ZPackage packet = new();
        packet.Write(permit.Chest);
        packet.Write(permit.Token);
        packet.Write(chest.OwnerRevision);
        packet.Write(chest.DataRevision);
        packet.Write(selectionId);
        if (survey == null)
        {
            packet.Write(FinishRemaining);
            return packet.GetArray();
        }
        packet.Write(survey.Terrain);
        packet.Write(survey.Neighbors.Count);
        foreach (var pair in survey.Neighbors)
        {
            packet.Write(pair.Key);
            packet.Write(pair.Value);
        }
        foreach (int index in deferredStations) packet.Write(index);
        return packet.GetArray();
    }

    internal static void Submit(Permit permit, byte[] request)
    {
        if (ZNet.instance.IsServer()) ReceiveBuild(0L, new ZPackage(request));
        else
        {
            // The owner must not transfer the chest, spend or refund its old balance
            // while waiting for the server's replacement snapshot.
            if (!permit.AwaitingSettlement) ZDOMan.instance.ForceSendZDO(permit.Chest);
            permit.AwaitingSettlement = true;
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.instance.GetServerPeerID(), BuildRpc, new ZPackage(request));
        }
    }

    private static bool TryGetActor(long sender, out long playerId, out Vector3 position)
    {
        playerId = 0;
        position = default;
        if (sender == 0)
        {
            if (!Player.m_localPlayer || Player.m_localPlayer.IsDead()) return false;
            position = Player.m_localPlayer.transform.position;
            playerId = Player.m_localPlayer.GetPlayerID();
            return playerId != 0;
        }
        if (!ZoneBlueprintPlanRpc.TryResolveRequester(sender, out playerId, out _, out _) || playerId == 0) return false;
        var peer = ZNet.instance.GetPeer(sender);
        var actor = peer == null ? null : ZDOMan.instance.GetZDO(peer.m_characterID);
        if (actor == null || actor.GetOwner() != sender || actor.GetBool(ZDOVars.s_dead) ||
            actor.GetPrefab() != Game.instance.m_playerPrefab.name.GetStableHashCode()) return false;
        position = actor.GetPosition();
        return true;
    }

    private static void ReceiveBuild(long sender, ZPackage packet)
    {
        const int maxBytes = 256 + Survey.MaxTerrainBytes + 13 * Survey.MaxNeighbors + 4 * MaxDeferredStations;
        if (!ZNet.instance || !ZNet.instance.IsServer() || packet.Size() > maxBytes) return;
        try
        {
            ZDOID id = packet.ReadZDOID();
            string token = packet.ReadString();
            ushort generation = packet.ReadUShort();
            uint revision = packet.ReadUInt();
            string selectionId = packet.ReadString();
            if (selectionId.Length != 44 ||
                !Permits.TryGetValue(id, out var held) || held.Sender != sender || held.Token != token ||
                held.Building || Time.realtimeSinceStartup >= held.Expires) return;
            // A retried request must return the original result without spending again.
            if (held.Result != null)
            {
                SendResult(held, id);
                return;
            }
            if (held.Committed || ZDOMan.instance == null) return;
            var chest = ZDOMan.instance.GetZDO(id);
            if (chest == null || !chest.IsValid() || chest.GetPrefab() != ZoneBlueprintPlanChestPrefab.PrefabHash) return;
            // A request may arrive before the owner's last deposit or ownership update.
            if (chest.DataRevision < revision || chest.OwnerRevision < generation) return;
            int bytes = packet.ReadInt();
            Survey? survey = null;
            HashSet<int>? deferredStations = null;
            if (bytes == FinishRemaining)
            {
                if (packet.GetPos() != packet.Size()) return;
            }
            else
            {
                if (bytes < 1 || bytes > Survey.MaxTerrainBytes || bytes > packet.Size() - packet.GetPos() - 4) return;
                survey = new Survey(packet.ReadByteArray(bytes));
                int count = packet.ReadInt();
                if (count < 0 || count > Survey.MaxNeighbors) return;
                for (int i = 0; i < count; i++)
                {
                    var neighbor = packet.ReadZDOID();
                    if (neighbor == ZDOID.None || survey.Neighbors.ContainsKey(neighbor)) return;
                    survey.Neighbors.Add(neighbor, packet.ReadBool());
                }
                while (packet.GetPos() < packet.Size())
                {
                    int index = packet.ReadInt();
                    deferredStations ??= [];
                    if (index < 0 || deferredStations.Count >= MaxDeferredStations || !deferredStations.Add(index)) return;
                }
            }
            held.Building = true;
            HomesteadPlugin.Instance.StartCoroutine(BuildStages(held, id, generation, revision, selectionId, survey, deferredStations));
        }
        catch (Exception ex) { HomesteadPlugin.HomesteadLogger.LogWarning($"Invalid blueprint build request: {ex.Message}"); }
    }

    private static IEnumerator BuildStages(ServerPermit held, ZDOID id, ushort generation, uint revision, string selectionId,
        Survey? survey, HashSet<int>? deferredStations)
    {
        ZoneBlueprintPlanAnchor.ConstructionPlan? plan = null;
        int settled = held.InitialRevision;
        long actor = 0;
        while (Permits.TryGetValue(id, out var current) && current == held && !held.Committed &&
               Time.realtimeSinceStartup < held.Expires && ZNet.instance && ZNet.instance.IsServer())
        {
            try
            {
                var chest = ZDOMan.instance?.GetZDO(id);
                if (chest == null || !chest.IsValid() || chest.GetPrefab() != ZoneBlueprintPlanChestPrefab.PrefabHash ||
                    chest.GetOwner() != (held.Sender == 0 ? ZNet.GetUID() : held.Sender) ||
                    chest.OwnerRevision != generation || chest.DataRevision != revision ||
                    chest.GetInt(ZoneBlueprintPlanAnchor.RevisionKey) != settled ||
                    chest.GetInt(ZDOVars.s_inUse) != 0 || chest.GetBool("hs_plan_confirmed") ||
                    !HasEmptyPhysicalInventory(chest) ||
                    !TryGetActor(held.Sender, out long playerId, out var position) ||
                    (actor != 0 && actor != playerId) || (position - chest.GetPosition()).sqrMagnitude > 100f)
                    break;
                actor = playerId;
                plan ??= new ZoneBlueprintPlanAnchor.ConstructionPlan(chest, selectionId, survey, deferredStations, actor, position);
                // Recheck the permit, actor, owner and revisions after each
                // planning slice. No debit until the whole selection matches.
                if (plan.FinishSelection())
                {
                    if (!plan.BuildBatch(chest, actor, position)) break;
                    generation = chest.OwnerRevision;
                    revision = chest.DataRevision;
                    settled = chest.GetInt(ZoneBlueprintPlanAnchor.RevisionKey);
                    held.Committed = chest.GetBool("hs_plan_confirmed");
                    if (plan.Done) break;
                }
            }
            catch (Exception ex)
            {
                HomesteadPlugin.HomesteadLogger.LogWarning($"Blueprint construction stopped: {ex.Message}");
                break;
            }
            yield return null;
        }

        held.Building = false;
        if (!Permits.TryGetValue(id, out var active) || active != held || !ZNet.instance) yield break;
        ZPackage response = new();
        response.Write(held.Token);
        response.Write(plan?.Built ?? 0);
        response.Write(settled);
        response.Write(held.Committed);
        held.Result = response.GetArray();
        SendResult(held, id);
    }

    private static void SendResult(ServerPermit held, ZDOID id)
    {
        ZPackage result = new(held.Result!);
        if (held.Sender == 0) ReceiveBuilt(0, result);
        else if (ZNet.instance.GetPeer(held.Sender) != null)
        {
            if (!held.Committed) ZDOMan.instance.ForceSendZDO(held.Sender, id);
            ZRoutedRpc.instance.InvokeRoutedRPC(held.Sender, BuiltRpc, result);
        }
    }

    private static void ReceiveBuilt(long sender, ZPackage packet)
    {
        if (ZNet.instance == null || ZRoutedRpc.instance == null || _active is not { } permit ||
            (ZNet.instance.IsServer() ? sender != 0 : sender != ZRoutedRpc.instance.GetServerPeerID())) return;
        if (packet.Size() != 42 || permit.Built >= 0 || packet.ReadString() != permit.Token) return;
        permit.Built = packet.ReadInt();
        permit.SettledRevision = packet.ReadInt();
        permit.Finished = packet.ReadBool();
    }

    private static void ReceiveResponse(long sender, ZPackage package)
    {
        if (ZNet.instance == null || ZRoutedRpc.instance == null ||
            (ZNet.instance.IsServer() ? sender != 0L : sender != ZRoutedRpc.instance.GetServerPeerID())) return;
        try
        {
            string token = package.ReadString();
            int sequence = package.ReadInt();
            if (_active is not { } permit || permit.Token != token || permit.Sequence != sequence) return;
            permit.Denied = !package.ReadBool();
            permit.Creator = package.ReadLong();
            permit.CreatorName = package.ReadString();
            permit.CreatorPlatformIndex = package.ReadInt();
            permit.Answered = true;
            // Measure from request send, not reply arrival: delayed replies cannot revive an expired permit.
            permit.ValidUntil = permit.SentAt + ClientTimeout;
        }
        catch (Exception ex) { HomesteadPlugin.HomesteadLogger.LogWarning($"Invalid blueprint confirmation response: {ex.Message}"); }
    }
}
