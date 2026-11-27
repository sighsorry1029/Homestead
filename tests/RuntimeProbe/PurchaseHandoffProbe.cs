using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    private const string HandoffRequestRpc = "sighsorry.Homestead_PurchaseOwnerV1";
    private const string HandoffResponseRpc = "sighsorry.Homestead_PurchaseOwnerResultV1";
    private const string HandoffHelloRpc = "sighsorry.Homestead_PurchaseOwnerHelloV1";
    private const string HandoffReadyRpc = "sighsorry.Homestead_PurchaseOwnerReadyV1";
    private const long HandoffBuyer = 725190001L;
    private const long HandoffSeller = 725190002L;

    // Real localhost TCP/RPC delivery with controlled authenticated peer/character
    // identities. Executes the production receiver and real catalog purchase;
    // it is not a second logged-in game client or client UI-response test.
    private IEnumerator CheckPurchaseHandoff()
    {
        Check(ZNet.instance && ZNet.instance.IsServer(), "purchase handoff fixture runs on an isolated native server/host");
        Type handoff = mod.GetType("Homestead.ZoneBlueprintPurchaseHandoff", true);
        foreach (var original in new[] {
            AccessTools.Method(typeof(ZRoutedRpc), nameof(ZRoutedRpc.AddPeer), new[] { typeof(ZNetPeer) }),
            AccessTools.Method(typeof(ZRoutedRpc), nameof(ZRoutedRpc.RemovePeer), new[] { typeof(ZNetPeer) }),
            AccessTools.Method(typeof(ZDO), nameof(ZDO.SetOwner), new[] { typeof(long) }),
            AccessTools.Method(typeof(ZNetView), nameof(ZNetView.IsOwner), Type.EmptyTypes),
            AccessTools.Method(typeof(Container), "Save", Type.EmptyTypes),
            AccessTools.Method(typeof(Container), "Load", Type.EmptyTypes) })
        {
            var patches = Harmony.GetPatchInfo(original);
            Check(patches != null && patches.Prefixes.Concat(patches.Postfixes).Any(p => p.PatchMethod.DeclaringType == handoff),
                "purchase handoff patch installed on original " + original.DeclaringType.Name + "." + original.Name);
        }

        string store = (string)mod.GetType("Homestead.ZoneBlueprintStoreDraftRepository", true).GetProperty("StoreDirectory", Any).GetValue(null);
        string root = Path.GetFullPath(BepInEx.Paths.GameRootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Check(Path.GetFullPath(store).StartsWith(root, StringComparison.OrdinalIgnoreCase), "purchase catalog fixture storage stays in isolated game root");
        object originalCatalog = Call("ZoneBlueprintStoreDraftRepository", "LoadCatalogSnapshot");
        object catalog = Call("ZoneBlueprintStoreDraftRepository", "CloneCatalog", originalCatalog);
        string blueprintPath = null;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        var peers = new List<HandoffEndpoint>();
        var targets = new List<ZDO>();
        bool sceneEnabled = ZNetScene.instance.enabled;
        try
        {
            ZNetScene.instance.enabled = false;
            listener.Start();
            var point = new Vector3(0f, 3000f, 0f);
            var owner = HandoffConnect(listener, 0, HandoffBuyer, point, handoff);
            peers.Add(owner);
            var reconnect = HandoffConnect(listener, 1, HandoffBuyer, point, handoff);
            peers.Add(reconnect);
            var stranger = HandoffConnect(listener, 2, HandoffBuyer + 7, point, handoff);
            peers.Add(stranger);
            foreach (var endpoint in peers)
            {
                endpoint.Client.Invoke(HandoffHelloRpc, 2);
                HandoffPump(peers, () => endpoint.Capabilities.Contains(2), "receipt protocol capability");
            }
            owner.Client.Invoke(HandoffHelloRpc, 1);
            HandoffPump(peers, () => owner.Capabilities.Contains(1), "server capability handshake");
            Check(owner.Capabilities.Last() == 1, "enabled native server acknowledges the purchase handoff protocol through TCP");

            object blueprint = Call("ZoneBlueprintFileFormat", "Deserialize",
                "#Name:handoff_probe\n#Pieces\nwood_floor;Building;0;0;0;0;0;0;1;\"\";1;1;1\n", "handoff_probe");
            object lease = Call("ZoneBlueprintStoreDraftRepository", "CreateDraft", "handoff_probe", blueprint);
            string listingId = (string)lease.GetType().GetProperty("ListingId").GetValue(lease);
            string blueprintFile = (string)lease.GetType().GetProperty("BlueprintFile").GetValue(lease);
            blueprintPath = Path.Combine(store, blueprintFile);
            object listing = Activator.CreateInstance(mod.GetType("Homestead.ZoneBlueprintStoreListing", true));
            HandoffSet(listing, "ListingId", listingId);
            HandoffSet(listing, "Name", "receipt_probe_" + Guid.NewGuid().ToString("N"));
            HandoffSet(listing, "SellerName", "Handoff seller fixture");
            HandoffSet(listing, "SellerPlayerId", HandoffSeller);
            HandoffSet(listing, "BlueprintFile", blueprintFile);
            HandoffSet(listing, "EntryCount", 1);
            HandoffSet(listing, "Active", true);
            ((IList)HandoffGet(listing, "PriceItems")).Add(HandoffPrice(2));
            ((IList)HandoffGet(catalog, "Listings")).Add(listing);
            HandoffSaveCatalog(catalog);

            // Reject a stale generation before adopting any owner payload.
            var stale = HandoffChest(owner, listingId, blueprintFile, point, targets);
            byte[] before = HandoffSnapshot(stale);
            var stalePacket = HandoffPacket(owner, stale, Guid.NewGuid().ToString("N"),
                generation: (ushort)(stale.OwnerRevision - 1));
            int expectedReplies = owner.Replies.Count + 1;
            owner.Client.Invoke(HandoffRequestRpc, new ZPackage(stalePacket));
            HandoffPump(peers, () => owner.Replies.Count >= expectedReplies, "stale generation rejection");
            Check(!owner.Replies.Last().Success && stale.GetOwner() == owner.Peer.m_uid && before.SequenceEqual(HandoffSnapshot(stale)) &&
                HandoffPurchaseCount(listingId) == 0, "stale ownership generation cannot mutate escrow or credit a seller");

            // The real socket identity, rather than a claimed buyer or owner, is
            // used. This actor owns its character, but does not own the chest.
            var wrongPeer = HandoffChest(owner, listingId, blueprintFile, point, targets);
            before = HandoffSnapshot(wrongPeer);
            expectedReplies = stranger.Replies.Count + 1;
            stranger.Client.Invoke(HandoffRequestRpc, new ZPackage(HandoffPacket(stranger, wrongPeer, Guid.NewGuid().ToString("N"))));
            HandoffPump(peers, () => stranger.Replies.Count >= expectedReplies, "wrong socket owner rejection");
            Check(!stranger.Replies.Last().Success && wrongPeer.GetOwner() == owner.Peer.m_uid &&
                before.SequenceEqual(HandoffSnapshot(wrongPeer)) && HandoffPurchaseCount(listingId) == 0,
                "authenticated nonowner peer cannot submit another owner's purchase snapshot");

            var wrongBuyer = HandoffChest(stranger, listingId, blueprintFile, point, targets);
            before = HandoffSnapshot(wrongBuyer);
            expectedReplies = stranger.Replies.Count + 1;
            stranger.Client.Invoke(HandoffRequestRpc, new ZPackage(HandoffPacket(stranger, wrongBuyer, Guid.NewGuid().ToString("N"))));
            HandoffPump(peers, () => stranger.Replies.Count >= expectedReplies, "wrong buyer rejection");
            Check(!stranger.Replies.Last().Success && before.SequenceEqual(HandoffSnapshot(wrongBuyer)) &&
                HandoffPurchaseCount(listingId) == 0, "even a current chest owner cannot spend another buyer's ledger");

            CheckReceiptPreflight(owner, peers, listingId, blueprintFile, point, targets);

            // A current owner's explicit immutable snapshot is the authority.
            // The server deliberately has a higher revision with empty escrow.
            var approved = HandoffChest(owner, listingId, blueprintFile, point, targets);
            ZDOID approvedId = approved.m_uid;
            string nonce = Guid.NewGuid().ToString("N");
            byte[] packet = HandoffPacket(owner, approved, nonce);
            approved.Set("hs_store_purchase_deposit_payload", "");
            approved.DataRevision += 31;
            expectedReplies = owner.Replies.Count + 1;
            owner.Client.Invoke(HandoffRequestRpc, new ZPackage(packet));
            HandoffPump(peers, () => owner.Replies.Count >= expectedReplies, "owner-authorized revision-ahead purchase");
            HandoffReply success = owner.Replies.Last();
            Check(success.Success && success.Id == approvedId && success.Owner == ZNet.GetUID() && success.Blueprint.Length > 0 &&
                HandoffPurchaseCount(listingId) == 1 && HandoffBalance() == 2,
                "native purchase adopts approved owner payload over divergent higher revision and commits exactly one payment");

            expectedReplies = owner.Replies.Count + 1;
            owner.Client.Invoke(HandoffRequestRpc, new ZPackage(packet));
            HandoffPump(peers, () => owner.Replies.Count >= expectedReplies, "duplicate immutable request");
            Check(owner.Replies.Last().Bytes.SequenceEqual(success.Bytes) && HandoffPurchaseCount(listingId) == 1 && HandoffBalance() == 2,
                "lost-response retry returns the cached blueprint without a second seller credit");

            // A fresh authenticated character/peer for the same buyer may replay
            // the exact request containing the previous character ID.
            expectedReplies = reconnect.Replies.Count + 1;
            reconnect.Client.Invoke(HandoffRequestRpc, new ZPackage(packet));
            HandoffPump(peers, () => reconnect.Replies.Count >= expectedReplies, "reconnect immutable request recovery");
            Check(reconnect.Replies.Last().Bytes.SequenceEqual(success.Bytes) && HandoffPurchaseCount(listingId) == 1 && HandoffBalance() == 2,
                "reconnect with a new character retrieves the original final outcome once");

            // Reuse the committed nonce for a different valid target. A queued
            // independent rejection is a TCP ordering fence, so this does not
            // claim absence merely because a short sleep happened to expire.
            var changed = HandoffChest(owner, listingId, blueprintFile, point, targets);
            byte[] changedBefore = HandoffSnapshot(changed);
            int repliesBefore = owner.Replies.Count;
            owner.Client.Invoke(HandoffRequestRpc, new ZPackage(HandoffPacket(owner, changed, nonce)));
            var fence = HandoffChest(owner, listingId, blueprintFile, point, targets);
            owner.Client.Invoke(HandoffRequestRpc, new ZPackage(HandoffPacket(owner, fence, Guid.NewGuid().ToString("N"),
                generation: (ushort)(fence.OwnerRevision - 1))));
            HandoffPump(peers, () => owner.Replies.Count >= repliesBefore + 1, "changed-nonce payload ordering fence");
            Check(owner.Replies.Count == repliesBefore + 1 && !owner.Replies.Last().Success &&
                changedBefore.SequenceEqual(HandoffSnapshot(changed)) && HandoffPurchaseCount(listingId) == 1 && HandoffBalance() == 2,
                "a committed nonce with different contents is rejected without applying or replacing its cached result");

            // The first packet was lost before the server saw it. A reconnect
            // must cancel that immutable old-character request terminally, so a
            // delayed packet on the original connection cannot later charge it.
            var unsent = HandoffChest(owner, listingId, blueprintFile, point, targets);
            byte[] unsentBefore = HandoffSnapshot(unsent);
            byte[] unsentPacket = HandoffPacket(owner, unsent, Guid.NewGuid().ToString("N"));
            expectedReplies = reconnect.Replies.Count + 1;
            reconnect.Client.Invoke(HandoffRequestRpc, new ZPackage(unsentPacket));
            HandoffPump(peers, () => reconnect.Replies.Count >= expectedReplies, "unknown nonce reconnect cancellation");
            HandoffReply cancelled = reconnect.Replies.Last();
            Check(!cancelled.Success && cancelled.CancelledBeforeApply && unsent.GetOwner() == owner.Peer.m_uid &&
                unsentBefore.SequenceEqual(HandoffSnapshot(unsent)) && HandoffPurchaseCount(listingId) == 1 && HandoffBalance() == 2,
                "reconnect before first server delivery terminally cancels the old immutable request without payment");
            expectedReplies = owner.Replies.Count + 1;
            owner.Client.Invoke(HandoffRequestRpc, new ZPackage(unsentPacket));
            HandoffPump(peers, () => owner.Replies.Count >= expectedReplies, "original connection late cancelled request");
            Check(owner.Replies.Last().Bytes.SequenceEqual(cancelled.Bytes) && unsentBefore.SequenceEqual(HandoffSnapshot(unsent)) &&
                HandoffPurchaseCount(listingId) == 1 && HandoffBalance() == 2,
                "late first delivery on the original socket cannot execute a request cancelled during reconnect");

            HandoffOutcomeBounds(handoff);
            var capacity = HandoffChest(owner, listingId, blueprintFile, point, targets);
            string ledgerBeforeCapacity = capacity.GetString("hs_store_purchase_deposit_payload");
            FieldInfo resultBytes = AccessTools.Field(handoff, "_resultBytes");
            long originalResultBytes = (long)resultBytes.GetValue(null);
            try
            {
                resultBytes.SetValue(null, 128L * 1024 * 1024 - 1);
                expectedReplies = owner.Replies.Count + 1;
                owner.Client.Invoke(HandoffRequestRpc, new ZPackage(HandoffPacket(owner, capacity, Guid.NewGuid().ToString("N"))));
                HandoffPump(peers, () => owner.Replies.Count >= expectedReplies, "purchase response capacity preflight");
                Check(!owner.Replies.Last().Success && capacity.GetString("hs_store_purchase_deposit_payload") == ledgerBeforeCapacity &&
                    !capacity.GetBool("hs_store_confirmed") && HandoffPurchaseCount(listingId) == 1 && HandoffBalance() == 2,
                    "actual TCP purchase rejects an unretainable final response before escrow consumption or seller credit");
            }
            finally { resultBytes.SetValue(null, originalResultBytes); }

            CheckPurchaseDeliveryRecovery(success, reconnect, stranger, peers, listingId, blueprintPath);
            HandoffLoadedFreeze(handoff, point);
            HandoffClientResponses(handoff, owner, stranger, peers, point, targets);
            File.AppendAllText(report, "PASS PurchaseHandoff real TCP server purchase and client response validation; client role/peer identities are controlled in one native process, not two logged-in clients\n");
        }
        finally
        {
            foreach (var target in targets)
            {
                if (target == null || !target.IsValid() || ZDOMan.instance.GetZDO(target.m_uid) != target) continue;
                target.SetOwner(ZNet.GetUID());
                ZDOMan.instance.DestroyZDO(target);
            }
            foreach (var endpoint in peers)
            {
                if (endpoint.Actor != null && endpoint.Actor.IsValid())
                {
                    endpoint.Actor.SetOwner(ZNet.GetUID());
                    ZDOMan.instance.DestroyZDO(endpoint.Actor);
                }
                ZRoutedRpc.instance.RemovePeer(endpoint.Peer);
                ZNet.instance.GetPeers().Remove(endpoint.Peer);
                ZDOMan.instance.RemovePeer(endpoint.Peer);
                endpoint.Peer.m_rpc.Dispose();
                endpoint.Client.Dispose();
            }
            listener.Stop();
            if (ZNetScene.instance) ZNetScene.instance.enabled = sceneEnabled;
            HandoffSaveCatalog(originalCatalog);
            if (blueprintPath != null && File.Exists(blueprintPath)) File.Delete(blueprintPath);
        }
        yield break;
    }

    private sealed class HandoffEndpoint
    {
        internal ZNetPeer Peer;
        internal ZRpc Client;
        internal ZDO Actor;
        internal readonly List<HandoffReply> Replies = new List<HandoffReply>();
        internal readonly List<int> Capabilities = new List<int>();
    }

    private void HandoffLoadedFreeze(Type handoff, Vector3 point)
    {
        var frozen = (HashSet<ZDOID>)AccessTools.Field(handoff, "Frozen").GetValue(null);
        var instances = new List<GameObject>();
        ZDO state = null;
        try
        {
            Container chest = CfcChest("piece_chest_blueprint_store_purchase", point + Vector3.up * 2, HandoffBuyer, instances);
            ZNetView view = chest.GetComponent<ZNetView>();
            state = view.GetZDO();
            CfcAdd(chest.GetInventory(), "Wood", 1);
            AccessTools.Method(typeof(Container), "Save").Invoke(chest, null);
            byte[] saved = state.GetByteArray(ZDOVars.s_items).ToArray();
            frozen.Add(state.m_uid);
            Check(state.IsOwner() && !view.IsOwner(), "frozen loaded chest preserves raw network owner while masking native operation ownership");
            long owner = state.GetOwner();
            ushort generation = state.OwnerRevision;
            state.SetOwner(owner + 1729);
            Check(state.GetOwner() == owner && state.OwnerRevision == generation, "frozen chest blocks public ownership handoff");

            CfcAdd(chest.GetInventory(), "Wood", 1);
            AccessTools.Method(typeof(Container), "Save").Invoke(chest, null);
            Check(saved.SequenceEqual(state.GetByteArray(ZDOVars.s_items)), "frozen container Save cannot overwrite its approved inventory payload");
            state.DataRevision++;
            bool loaded = (bool)AccessTools.Method(typeof(Container), "Load").Invoke(chest, null);
            Check(!loaded && chest.GetInventory().GetAllItems().Sum(item => item.m_stack) == 2,
                "frozen container Load cannot replace live inventory with a newly arrived payload");

            AccessTools.Method(typeof(Container), "OnDestroyed").Invoke(chest, null);
            Check(chest.GetInventory().GetAllItems().Sum(item => item.m_stack) == 2,
                "native Container.OnDestroyed cannot drop frozen inventory through masked ownership");
            WearNTear wear = chest.GetComponent<WearNTear>();
            Check(wear, "loaded purchase fixture has original WearNTear component");
            byte[] beforeDamage = HandoffSnapshot(state);
            var hit = new HitData();
            hit.m_damage.m_damage = 100000f;
            AccessTools.Method(typeof(WearNTear), "RPC_Damage").Invoke(wear, new object[] { owner, hit });
            Check(beforeDamage.SequenceEqual(HandoffSnapshot(state)) && chest,
                "native WearNTear damage handler cannot damage a frozen purchase chest");
            ZNetScene.instance.Destroy(chest.gameObject);
            Check(chest && view.IsValid() && ZNetScene.instance.FindInstance(state) == view,
                "native scene destruction is blocked while the loaded chest is frozen");
        }
        finally
        {
            if (state != null) frozen.Remove(state.m_uid);
            foreach (GameObject instance in instances)
            {
                if (!instance) continue;
                ZNetView view = instance.GetComponent<ZNetView>();
                if (view && view.IsValid())
                {
                    view.GetZDO().Set("hs_store_confirmed", true);
                    view.Destroy();
                }
                else Destroy(instance);
            }
        }
    }

    private void HandoffOutcomeBounds(Type handoff)
    {
        FieldInfo preparing = AccessTools.Field(handoff, "_preparing");
        FieldInfo resultBytes = AccessTools.Field(handoff, "_resultBytes");
        object previous = preparing.GetValue(null);
        long previousBytes = (long)resultBytes.GetValue(null);
        Check(previous == null, "outcome size fixture runs outside an active purchase");
        object preparation = Activator.CreateInstance(handoff.GetNestedType("Preparation", BindingFlags.NonPublic), true);
        object response = Call("ZoneBlueprintStoreDtos", "Status", "confirm_purchase", false, "");
        MethodInfo canDeliver = AccessTools.Method(handoff, "CanDeliverOutcome");
        FieldInfo retainedPacket = AccessTools.Field(preparation.GetType(), "Packet");
        try
        {
            preparing.SetValue(null, preparation);
            HandoffSet(response, "BlueprintPayload", new byte[32 * 1024 * 1024]);
            Check(!(bool)canDeliver.Invoke(null, new[] { response }) && retainedPacket.GetValue(preparation) == null,
                "production outcome preflight rejects a payload whose exact response exceeds 32 MiB");
            HandoffSet(response, "BlueprintPayload", new byte[0]);
            resultBytes.SetValue(null, 128L * 1024 * 1024 - 1);
            Check(!(bool)canDeliver.Invoke(null, new[] { response }) && retainedPacket.GetValue(preparation) == null,
                "production outcome preflight rejects insufficient retry-cache space without retaining a success packet");
        }
        finally
        {
            preparing.SetValue(null, previous);
            resultBytes.SetValue(null, previousBytes);
        }
    }

    private void HandoffClientResponses(Type handoff, HandoffEndpoint server, HandoffEndpoint stranger,
        IReadOnlyList<HandoffEndpoint> endpoints, Vector3 point, ICollection<ZDO> targets)
    {
        // No yield or Unity Update occurs in this scope. Only the original RPC
        // receive loops run, and every altered native role/list field is restored.
        FieldInfo isServer = AccessTools.Field(typeof(ZNet), "m_isServer");
        FieldInfo connection = AccessTools.Field(typeof(ZNet), "m_connectionStatus");
        FieldInfo clientField = AccessTools.Field(handoff, "_client");
        var frozen = (HashSet<ZDOID>)AccessTools.Field(handoff, "Frozen").GetValue(null);
        var capable = (HashSet<ZNetPeer>)AccessTools.Field(handoff, "CapableServers").GetValue(null);
        ZNetPeer[] previousCapable = capable.ToArray();
        bool wasServer = (bool)isServer.GetValue(null);
        object oldConnection = connection.GetValue(null);
        var peerList = ZNet.instance.GetPeers();
        ZNetPeer[] oldPeers = peerList.ToArray();
        object previousClient = clientField.GetValue(null);
        Check(previousClient == null, "client response fixture starts without an unrelated pending purchase");
        int fences = 0;
        const string fenceRpc = "Homestead.Probe.HandoffResponseFence";
        server.Peer.m_rpc.Register<int>(fenceRpc, (rpc, value) => fences++);
        stranger.Peer.m_rpc.Register<int>(fenceRpc, (rpc, value) => fences++);
        ZDO state = ZDOMan.instance.CreateNewZDO(point, "piece_chest_blueprint_store_purchase".GetStableHashCode());
        targets.Add(state);
        state.SetOwner(ZNet.GetUID());
        state.OwnerRevision = 17;
        const ushort requestedGeneration = 17;
        string nonce = Guid.NewGuid().ToString("N");
        const string hash = "fixture immutable request fingerprint";
        object pending = Activator.CreateInstance(handoff.GetNestedType("ClientRequest", BindingFlags.NonPublic), true);
        foreach (var pair in new[] {
            new KeyValuePair<string, object>("Nonce", nonce), new KeyValuePair<string, object>("Hash", hash),
            new KeyValuePair<string, object>("Chest", state.m_uid), new KeyValuePair<string, object>("Generation", requestedGeneration),
            new KeyValuePair<string, object>("World", ZNet.instance.GetWorldUID()) })
            AccessTools.Field(pending.GetType(), pair.Key).SetValue(pending, pair.Value);
        object result = Call("ZoneBlueprintStoreDtos", "Status", "confirm_purchase", false, "");
        string yaml = (string)mod.GetType("Homestead.HomesteadYaml", true).GetMethods(Any)
            .Single(method => method.Name == "Serialize" && method.IsGenericMethodDefinition && method.GetParameters().Length == 1)
            .MakeGenericMethod(result.GetType()).Invoke(null, new[] { result });
        Func<string, ushort, bool, ZPackage> response = (digest, revision, cancelledBeforeApply) =>
        {
            var packet = new ZPackage();
            packet.Write(nonce); packet.Write(digest); packet.Write(state.m_uid);
            packet.Write(server.Peer.m_uid); packet.Write(revision); packet.Write(cancelledBeforeApply); packet.Write(yaml); packet.Write(new byte[0]);
            return packet;
        };
        Action<HandoffEndpoint, ZPackage> deliver = (sender, packet) =>
        {
            int expected = fences + 1;
            sender.Client.Invoke(HandoffResponseRpc, packet);
            sender.Client.Invoke(fenceRpc, expected);
            HandoffPump(endpoints, () => fences >= expected, "client response ordering fence");
        };
        Action<HandoffEndpoint, int> ready = (sender, version) =>
        {
            int expected = fences + 1;
            sender.Client.Invoke(HandoffReadyRpc, version);
            sender.Client.Invoke(fenceRpc, expected);
            HandoffPump(endpoints, () => fences >= expected, "client capability ordering fence");
        };
        try
        {
            peerList.Remove(server.Peer);
            peerList.Insert(0, server.Peer);
            isServer.SetValue(null, false);
            connection.SetValue(null, Enum.Parse(connection.FieldType, "Connected"));
            Check(ZNet.instance.GetServerPeer() == server.Peer, "native client peer selection binds the designated real TCP connection");
            capable.Remove(server.Peer);
            capable.Remove(stranger.Peer);
            ready(stranger, 1);
            Check(!capable.Contains(stranger.Peer) && !capable.Contains(server.Peer),
                "a different socket cannot advertise purchase capability for the selected server");
            ready(server, 0);
            Check(!capable.Contains(server.Peer), "unsupported server response keeps purchase handoff disabled");
            ready(server, 1);
            Check(capable.Contains(server.Peer), "the selected server's protocol acknowledgement enables handoff");
            ready(server, 0);
            Check(!capable.Contains(server.Peer), "an explicit unsupported response revokes previously advertised capability");
            ready(server, 1);
            ZRoutedRpc.instance.RemovePeer(server.Peer);
            Check(!capable.Contains(server.Peer), "native peer removal clears previously advertised handoff capability");
            ZRoutedRpc.instance.AddPeer(server.Peer);
            ready(server, 1);
            Check(capable.Contains(server.Peer), "a re-registered connection must receive a fresh protocol acknowledgement");
            byte[] request = HandoffPacket(server, state, nonce);
            AccessTools.Field(pending.GetType(), "Packet").SetValue(pending, request);
            byte[] receivedRetry = null;
            server.Client.Register<ZPackage>(HandoffRequestRpc, (rpc, packet) => receivedRetry = packet.GetArray());
            FieldInfo worldField = AccessTools.Field(typeof(ZNet), "m_world");
            World connectedWorld = ZNet.instance.GetWorld();
            try
            {
                worldField.SetValue(null, null);
                Call("ZoneBlueprintPurchaseHandoff", "Update");
                clientField.SetValue(null, pending);
                frozen.Add(state.m_uid);
                Call("ZoneBlueprintPurchaseHandoff", "Update");
                Check(ReferenceEquals(clientField.GetValue(null), pending) && frozen.Contains(state.m_uid) &&
                    (float)AccessTools.Field(pending.GetType(), "NextSend").GetValue(pending) == 0f,
                    "frames before world data preserve the pending purchase, retry deadline and chest freeze");
            }
            finally { worldField.SetValue(null, connectedWorld); }
            Call("ZoneBlueprintPurchaseHandoff", "Update");
            HandoffPump(endpoints, () => receivedRetry != null, "retry after world data arrives");
            Check(request.SequenceEqual(receivedRetry), "returning to the same world resends the original purchase packet");

            deliver(stranger, response(hash, requestedGeneration + 1, false));
            Check(ReferenceEquals(clientField.GetValue(null), pending) && frozen.Contains(state.m_uid) && state.IsOwner(),
                "a response on a different authenticated socket cannot release a pending purchase");
            deliver(server, response(hash + " changed", requestedGeneration + 1, false));
            Check(ReferenceEquals(clientField.GetValue(null), pending) && frozen.Contains(state.m_uid) && state.IsOwner(),
                "a mismatched immutable request hash cannot release a pending purchase");
            deliver(server, response(hash, requestedGeneration - 1, false));
            Check(ReferenceEquals(clientField.GetValue(null), pending) && frozen.Contains(state.m_uid) && state.IsOwner(),
                "an older ownership generation cannot release a locally owned pending purchase");

            // Controlled native replica state: ownership replication has arrived
            // before the response. The response still needs its generation floor.
            state.SetOwnerInternal(server.Peer.m_uid);
            state.OwnerRevision = requestedGeneration + 1;
            deliver(server, response(hash, requestedGeneration - 1, false));
            Check(ReferenceEquals(clientField.GetValue(null), pending) && frozen.Contains(state.m_uid) &&
                state.GetOwner() == server.Peer.m_uid && state.OwnerRevision == requestedGeneration + 1,
                "an older response remains rejected after ownership replication has arrived first");

            state.SetOwnerInternal(ZNet.GetUID());
            state.OwnerRevision = requestedGeneration;
            deliver(server, response(hash, requestedGeneration + 1, false));
            Check(clientField.GetValue(null) == null && !frozen.Contains(state.m_uid) &&
                state.GetOwner() == server.Peer.m_uid && state.OwnerRevision == requestedGeneration + 1,
                "the exact authenticated final response updates owner generation and releases the frozen request");
            deliver(server, response(hash, requestedGeneration + 1, false));
            Check(clientField.GetValue(null) == null && !frozen.Contains(state.m_uid) && state.OwnerRevision == requestedGeneration + 1,
                "a duplicate final response cannot reactivate or repeat a completed request");

            state.SetOwnerInternal(ZNet.GetUID());
            state.OwnerRevision = requestedGeneration;
            clientField.SetValue(null, pending);
            frozen.Add(state.m_uid);
            deliver(server, response(hash, requestedGeneration - 1, true));
            Check(clientField.GetValue(null) == null && !frozen.Contains(state.m_uid) && state.IsOwner() &&
                state.OwnerRevision == requestedGeneration,
                "authenticated cancellation-before-apply releases the request without applying an older owner snapshot");
        }
        finally
        {
            clientField.SetValue(null, previousClient);
            frozen.Remove(state.m_uid);
            isServer.SetValue(null, wasServer);
            connection.SetValue(null, oldConnection);
            peerList.Clear();
            peerList.AddRange(oldPeers);
            capable.Clear();
            capable.UnionWith(previousCapable);
        }
    }

    private sealed class HandoffReply
    {
        internal string Nonce;
        internal ZDOID Id;
        internal long Owner;
        internal bool Success;
        internal bool CancelledBeforeApply;
        internal object Payload;
        internal byte[] Blueprint;
        internal byte[] Bytes;
    }

    private HandoffEndpoint HandoffConnect(TcpListener listener, int number, long buyer, Vector3 point, Type handoff)
    {
        TcpClient remote = ZSocket2.CreateSocket();
        remote.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        TcpClient local = listener.AcceptTcpClient();
        local.NoDelay = true;
        var endpoint = new HandoffEndpoint
        {
            Client = new ZRpc(new ZSocket2(remote)), Peer = new ZNetPeer(new ZSocket2(local), false)
        };
        endpoint.Peer.m_uid = 72891230000L + number;
        endpoint.Peer.m_playerID = buyer;
        endpoint.Peer.m_playerName = "Purchase buyer fixture " + number;
        endpoint.Peer.m_refPos = point;
        GameObject playerPrefab = (GameObject)AccessTools.Field(typeof(Game), "m_playerPrefab").GetValue(Game.instance);
        int prefab = playerPrefab.name.GetStableHashCode();
        endpoint.Actor = ZDOMan.instance.CreateNewZDO(point, prefab);
        endpoint.Actor.SetPrefab(prefab);
        endpoint.Actor.Set(ZDOVars.s_playerID, buyer);
        endpoint.Actor.SetOwner(endpoint.Peer.m_uid);
        endpoint.Peer.m_characterID = endpoint.Actor.m_uid;
        endpoint.Client.Register<int>(HandoffReadyRpc, (rpc, version) => endpoint.Capabilities.Add(version));
        endpoint.Client.Register<ZPackage>(HandoffResponseRpc, (rpc, response) =>
        {
            byte[] bytes = response.GetArray().ToArray();
            string nonce = response.ReadString();
            response.ReadString(); // immutable request digest
            ZDOID id = response.ReadZDOID();
            long owner = response.ReadLong();
            response.ReadUShort();
            bool cancelledBeforeApply = response.ReadBool();
            object envelope = HandoffDeserialize("ZoneBlueprintStoreRpcEnvelope", response.ReadString());
            byte[] blueprint = response.ReadByteArray();
            object payload = (string)HandoffGet(envelope, "Type") == "purchase_complete"
                ? HandoffDeserialize("ZoneBlueprintStorePurchaseCompleteResponse", (string)HandoffGet(envelope, "PayloadYaml")) : null;
            if (payload != null) HandoffSet(payload, "BlueprintPayload", blueprint);
            endpoint.Replies.Add(new HandoffReply { Payload = payload, Nonce = nonce, Id = id, Owner = owner, Blueprint = blueprint, Bytes = bytes, CancelledBeforeApply = cancelledBeforeApply,
                Success = (string)HandoffGet(envelope, "Type") == "purchase_complete" && blueprint.Length > 0 });
        });
        ZNet.instance.GetPeers().Add(endpoint.Peer);
        ZDOMan.instance.AddPeer(endpoint.Peer);
        ZRoutedRpc.instance.AddPeer(endpoint.Peer);
        // Explicitly invoke the production idempotent registrar too. PatchInfo
        // assertions above independently ensure this is not hiding a missing patch.
        AccessTools.DeclaredMethod(handoff, "Connected", new[] { typeof(ZNetPeer) }).Invoke(null, new object[] { endpoint.Peer });
        return endpoint;
    }

    private void HandoffPump(IReadOnlyList<HandoffEndpoint> endpoints, Func<bool> completed, string stage)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 4)
        {
            foreach (var endpoint in endpoints)
            {
                endpoint.Peer.m_rpc.Update(0.001f);
                endpoint.Client.Update(0.001f);
            }
            if (completed()) return;
            Thread.Sleep(2);
        }
        throw new TimeoutException("Purchase handoff " + stage);
    }

    private ZDO HandoffChest(HandoffEndpoint owner, string listing, string blueprintFile, Vector3 point, ICollection<ZDO> fixtures)
    {
        int prefab = "piece_chest_blueprint_store_purchase".GetStableHashCode();
        var state = ZDOMan.instance.CreateNewZDO(point, prefab);
        fixtures.Add(state);
        state.SetPrefab(prefab);
        state.Persistent = true;
        state.Set(ZDOVars.s_creator, HandoffBuyer);
        CfcConfigurePurchase(state, HandoffBuyer, 2);
        string platform = (string)Call("HomesteadPlayerIdentity", "ResolvePeerPlatformId", owner.Peer, HandoffBuyer);
        Call("ZoneBlueprintChestLifecycle", "SetOwnerPlatformId", state, platform);
        state.Set("hs_store_listing", listing);
        state.Set("hs_store_blueprint_file", blueprintFile);
        state.Set("hs_store_purchase_deposit_payload", state.GetString("hs_store_price_payload"));
        var inventory = new Inventory("unloaded purchase fixture", null, 5, 2);
        var saved = new ZPackage();
        inventory.Save(saved);
        state.Set(ZDOVars.s_items, saved.GetArray());
        state.SetOwner(owner.Peer.m_uid);
        return state;
    }

    private byte[] HandoffPacket(HandoffEndpoint sender, ZDO chest, string nonce, ushort? generation = null)
    {
        var packet = new ZPackage();
        packet.Write(nonce);
        packet.Write(ZNet.instance.GetWorldUID());
        packet.Write(chest.m_uid);
        packet.Write(sender.Actor.m_uid);
        packet.Write(generation ?? chest.OwnerRevision);
        packet.Write(chest.DataRevision);
        packet.Write(chest.GetPosition());
        packet.Write(HandoffSnapshot(chest));
        return packet.GetArray();
    }

    private static byte[] HandoffSnapshot(ZDO state)
    {
        var packet = new ZPackage();
        state.Serialize(packet);
        return packet.GetArray();
    }

    private object HandoffPrice(int amount)
    {
        object price = Activator.CreateInstance(mod.GetType("Homestead.ZoneBlueprintStorePriceItem", true));
        string wood = ObjectDB.instance.GetItemPrefab("Wood").GetComponent<ItemDrop>().m_itemData.m_shared.m_name;
        HandoffSet(price, "PrefabName", "Wood"); HandoffSet(price, "ItemName", wood);
        HandoffSet(price, "DisplayName", wood); HandoffSet(price, "Amount", amount);
        return price;
    }

    private void HandoffSaveCatalog(object catalog)
    {
        object[] arguments = { catalog, null };
        bool saved = (bool)AccessTools.DeclaredMethod(mod.GetType("Homestead.ZoneBlueprintStoreDraftRepository", true),
            "TrySaveCatalogImmediate").Invoke(null, arguments);
        Check(saved, "purchase fixture catalog saved/restored: " + arguments[1]);
    }

    private int HandoffPurchaseCount(string id)
    {
        object catalog = Call("ZoneBlueprintStoreDraftRepository", "LoadCatalogSnapshot");
        object listing = ((IEnumerable)HandoffGet(catalog, "Listings")).Cast<object>().Single(item => (string)HandoffGet(item, "ListingId") == id);
        return (int)HandoffGet(listing, "PurchaseCount");
    }

    private int HandoffBalance()
    {
        object catalog = Call("ZoneBlueprintStoreDraftRepository", "LoadCatalogSnapshot");
        return ((IEnumerable)HandoffGet(catalog, "Balances")).Cast<object>()
            .Where(balance => (long)HandoffGet(balance, "SellerPlayerId") == HandoffSeller)
            .SelectMany(balance => ((IEnumerable)HandoffGet(balance, "Materials")).Cast<object>())
            .Where(item => (string)HandoffGet(item, "PrefabName") == "Wood").Sum(item => (int)HandoffGet(item, "Amount"));
    }

    private object HandoffDeserialize(string type, string yaml) => mod.GetType("Homestead.HomesteadYaml", true)
        .GetMethods(Any).Single(method => method.Name == "Deserialize" && method.IsGenericMethodDefinition && method.GetParameters().Length == 1)
        .MakeGenericMethod(mod.GetType("Homestead." + type, true)).Invoke(null, new object[] { yaml });

    private static object HandoffGet(object target, string name) => target.GetType().GetProperty(name).GetValue(target);
    private static void HandoffSet(object target, string name, object value) => target.GetType().GetProperty(name).SetValue(target, value);
}
