using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    private const string ClaimRpc = "sighsorry.Homestead_ClaimPurchaseV1";
    private const string ClaimResult = "sighsorry.Homestead_ClaimPurchaseResultV1";

    private static Action inspectReservation;
    private static bool RefuseEscrow(ref bool __result)
    {
        inspectReservation();
        __result = false;
        return false;
    }

    private void CheckReceiptPreflight(HandoffEndpoint owner, List<HandoffEndpoint> peers, string listingId, string file,
        Vector3 point, List<ZDO> targets)
    {
        var buyer = Call("ZoneBlueprintStoreAccess", "ResolveRequesterActor", null, owner.Peer.m_uid, HandoffBuyer);
        var world = ZNet.instance.GetWorldUID();
        object catalog = Call("ZoneBlueprintStoreDraftRepository", "LoadCatalogSnapshot");
        int baseline = ((IList)HandoffGet(catalog, "PendingDeliveries")).Count;
        var full = Call("ZoneBlueprintStoreDraftRepository", "CloneCatalog", catalog);
        var list = (IList)HandoffGet(full, "PendingDeliveries");
        for (int i = 0; i < 64; i++)
        {
            var r = Activator.CreateInstance(mod.GetType("Homestead.ZonePurchaseReceipt", true));
            HandoffSet(r, "Id", Guid.NewGuid().ToString("N")); HandoffSet(r, "World", world);
            HandoffSet(r, "Buyer", HandoffBuyer); HandoffSet(r, "Platform", HandoffGet(buyer, "PlatformId")); list.Add(r);
        }
        void Rejected(string label)
        {
            var chest = HandoffChest(owner, listingId, file, point, targets);
            int replies = owner.Replies.Count;
            owner.Client.Invoke(HandoffRequestRpc, new ZPackage(HandoffPacket(owner, chest, Guid.NewGuid().ToString("N"))));
            HandoffPump(peers, () => owner.Replies.Count > replies, label);
            Check(!owner.Replies.Last().Success && chest.GetString("hs_store_purchase_deposit_payload").Length > 0 &&
                HandoffPurchaseCount(listingId) == 0 && HandoffBalance() == 0, label);
        }
        try
        {
            HandoffSaveCatalog(full);
            Rejected("full receipt inbox rejects another purchase before charging");
        }
        finally { HandoffSaveCatalog(catalog); }

        var inject = new Harmony("sighsorry.Homestead.CompatibilityProbe.PurchaseReceipt");
        bool inspected = false;
        inspectReservation = () =>
        {
            var snapshot = (IList)HandoffGet(Call("ZoneBlueprintStoreDraftRepository", "LoadCatalogSnapshot"), "PendingDeliveries");
            object claim = Call("ZoneBlueprintPurchaseDelivery", "Process", world, buyer, "", false);
            inspected = snapshot.Count == baseline + 1 && !(bool)HandoffGet(claim, "Success");
        };
        try
        {
            inject.Patch(mod.GetType("Homestead.ZoneBlueprintStoreChest", true).GetMethod("TryTakePurchasePriceItems", Any),
                prefix: new HarmonyMethod(typeof(Probe), nameof(RefuseEscrow)));
            Rejected("failed escrow consumption preserves price and rolls back seller credit");
            Check(inspected && ((IList)HandoffGet(Call("ZoneBlueprintStoreDraftRepository", "LoadCatalogSnapshot"), "PendingDeliveries")).Count == baseline,
                "provisional receipt cannot be claimed and is removed on failed payment");
        }
        finally { inject.UnpatchSelf(); inspectReservation = null; }
    }

    private void CheckPurchaseDeliveryRecovery(HandoffReply purchase, HandoffEndpoint reconnect,
        HandoffEndpoint stranger, List<HandoffEndpoint> peers, string listingId, string draft)
    {
        object payload = purchase.Payload;
        string receipt = (string)HandoffGet(payload, "ReceiptId");
        long world = ZNet.instance.GetWorldUID();
        string name = (string)HandoffGet(payload, "Name");
        string path = (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", name);
        string collision = (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", name + "_2");
        string catalogPath = Path.Combine(Path.GetDirectoryName(draft), "catalog.yml");
        Check(Guid.TryParseExact(receipt, "N", out _) && path.StartsWith(BepInEx.Paths.GameRootPath, StringComparison.OrdinalIgnoreCase)
            && !File.Exists(path) && !Directory.Exists(path), "successful purchase includes a unique receipt for the isolated buyer");
        Func<IList> onDisk = () => (IList)HandoffGet(Call("ZoneBlueprintStoreDraftRepository", "ReadCatalogFile", catalogPath), "PendingDeliveries");
        Check(onDisk().Cast<object>().Any(r => (string)HandoffGet(r, "Id") == receipt && (bool)HandoffGet(r, "Paid")),
            "completed payment and claimable receipt survive a fresh disk read");

        var replies = new Dictionary<HandoffEndpoint, List<object>>();
        var capturedAcks = new List<byte[]>();
        var capturedQueries = new List<byte[]>();
        const string fence = "Homestead.Probe.DeliveryFence";
        int fences = 0;
        foreach (var ep in peers)
        {
            replies[ep] = new List<object>();
            ep.Client.Register<ZPackage>(ClaimResult, (_, result) =>
            {
                object[] args = { result, null };
                string yaml = (string)mod.GetType("Homestead.ZoneBlueprintNetworkPayload", true).GetMethods(Any)
                    .Single(m => m.Name == "ReadEnvelope" && m.GetParameters()[0].ParameterType == typeof(ZPackage)).Invoke(null, args);
                object body = HandoffDeserialize("ZoneBlueprintStorePurchaseCompleteResponse", yaml);
                HandoffSet(body, "BlueprintPayload", args[1]);
                replies[ep].Add(body);
            });
            ep.Client.Register<ZPackage>(ClaimRpc, (_, request) =>
            {
                request.ReadLong(); request.ReadString();
                (request.ReadBool() ? capturedAcks : capturedQueries).Add(request.GetArray());
            });
            ep.Client.Register<int>(fence, (_, n) => fences = n);
            ep.Peer.m_rpc.Register<int>(fence, (_, n) => ep.Peer.m_rpc.Invoke(fence, n));
        }
        void Exchange(HandoffEndpoint peer, ZPackage request)
        {
            int next = fences + 1;
            peer.Client.Invoke(ClaimRpc, request);
            peer.Client.Invoke(fence, next);
            HandoffPump(peers, () => fences >= next, "ordered delivery request");
        }
        ZPackage Request(long w, string id, bool ack)
        {
            var p = new ZPackage(); p.Write(w); p.Write(id); p.Write(ack); return p;
        }

        Player oldLocal = Player.m_localPlayer;
        var fixture = Instantiate((GameObject)AccessTools.Field(typeof(Game), "m_playerPrefab").GetValue(Game.instance),
            Vector3.up * 3000, Quaternion.identity);
        Player player = fixture.GetComponent<Player>();
        var role = AccessTools.Field(typeof(ZNet), "m_isServer");
        var connection = AccessTools.Field(typeof(ZNet), "m_connectionStatus");
        object oldConnection = connection.GetValue(null);
        bool oldRole = (bool)role.GetValue(null);
        var peerList = ZNet.instance.GetPeers();
        var oldPeers = peerList.ToArray();
        void WithClient(Action action)
        {
            // Same process, real client-side save and outgoing TCP ACK. Hold the ACK to simulate response loss.
            peerList.Remove(reconnect.Peer);
            peerList.Insert(0, reconnect.Peer);
            connection.SetValue(null, Enum.Parse(connection.FieldType, "Connected"));
            role.SetValue(null, false);
            try
            {
                Check(ZNet.instance.GetServerPeer() == reconnect.Peer, "delivery fixture targets the authenticated server socket");
                action();
            }
            finally
            {
                role.SetValue(null, oldRole);
                connection.SetValue(null, oldConnection);
                peerList.Clear(); peerList.AddRange(oldPeers);
            }
        }
        void Deliver(object result, HandoffEndpoint from = null) => WithClient(() =>
        {
            var packet = new ZPackage();
            string yaml = (string)mod.GetType("Homestead.HomesteadYaml", true).GetMethods(Any)
                .Single(m => m.Name == "Serialize" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1)
                .MakeGenericMethod(result.GetType()).Invoke(null, new[] { result });
            Call("ZoneBlueprintNetworkPayload", "WriteEnvelope", packet, yaml, HandoffGet(result, "BlueprintPayload"));
            var source = from ?? reconnect;
            source.Client.Invoke(ClaimResult, packet);
            int next = fences + 1;
            source.Client.Invoke(fence, next);
            HandoffPump(peers, () => fences >= next, "local ACK ordering fence");
        });
        try
        {
            player.SetPlayerID(HandoffBuyer, "Purchase receipt fixture");
            player.SetLocalPlayer();
            player.enabled = false;
            Directory.CreateDirectory(path);
            Deliver(payload);
            Check(capturedAcks.Count == 0 && onDisk().Count > 0, "real local write failure emits no ACK and leaves paid receipt on disk");
            Directory.Delete(path);
            File.WriteAllText(path, "existing buyer file");

            Call("ZoneBlueprintStore", "ResetForWorldSession");
            AccessTools.Field(mod.GetType("Homestead.ZoneBlueprintStoreDraftRepository"), "_catalogCacheLoaded").SetValue(null, false);
            object catalog = Call("ZoneBlueprintStoreDraftRepository", "LoadCatalogForEdit");
            var mine = Call("ZoneBlueprintStoreAccess", "ResolveRequesterActor", null, reconnect.Peer.m_uid, HandoffBuyer);
            var otherPlatform = Call("ZoneBlueprintStoreIdentity", "Actor", HandoffBuyer, "unrelated-platform");
            Call("ZoneBlueprintPurchaseDelivery", "Process", world, otherPlatform, receipt, true);
            Check(!(bool)HandoffGet(Call("ZoneBlueprintPurchaseDelivery", "Process", world, otherPlatform, "", false), "Success") &&
                onDisk().Cast<object>().Any(r => (string)HandoffGet(r, "Id") == receipt),
                "same character ID on another platform cannot fetch or acknowledge the receipt");
            object corrupted = Call("ZoneBlueprintStoreDraftRepository", "CloneCatalog", catalog);
            var entries = (IList)HandoffGet(corrupted, "PendingDeliveries");
            object bad = entries.Cast<object>().Single(r => (string)HandoffGet(r, "Id") == receipt);
            string missingId = Guid.NewGuid().ToString("N");
            HandoffSet(bad, "Id", missingId);
            HandoffSet(bad, "BlueprintFile", missingId + ".blueprint");
            entries.Add(onDisk().Cast<object>().Single(r => (string)HandoffGet(r, "Id") == receipt));
            try
            {
                HandoffSaveCatalog(corrupted);
                var missing = Call("ZoneBlueprintPurchaseDelivery", "Process", world, mine, "", false);
                var next = Call("ZoneBlueprintPurchaseDelivery", "Process", world, mine, missingId, false);
                Check(!(bool)HandoffGet(missing, "Success") && (string)HandoffGet(missing, "ReceiptId") == missingId &&
                    (bool)HandoffGet(next, "Success") && (string)HandoffGet(next, "ReceiptId") == receipt,
                    "unavailable draft retains its receipt and permits delivery of the next paid purchase");
            }
            finally { HandoffSaveCatalog(catalog); }
            object listings = HandoffGet(catalog, "Listings");
            object listing = ((IEnumerable)listings).Cast<object>().Single(l => (string)HandoffGet(l, "ListingId") == listingId);
            Check((int)HandoffGet(listing, "PurchaseCount") == 1, "one purchase recorded after client write failure");
            var removal = (IList)Activator.CreateInstance(listings.GetType());
            removal.Add(listing);
            object[] removeArgs = { catalog, removal, null };
            Check((bool)Call("ZoneBlueprintStoreDraftRepository", "TryRemoveListingsImmediate", removeArgs) && File.Exists(draft),
                "delisting retains the paid buyer's draft");
            Call("ZoneBlueprintStoreDraftRepository", "SweepOrphanDrafts", new HashSet<string>(), TimeSpan.Zero);
            Check(File.Exists(draft), "orphan sweep retains the outstanding delivery");

            Exchange(stranger, Request(world, receipt, true));
            Exchange(stranger, Request(world, "", false));
            Check(replies[stranger].Count == 1 && !(bool)HandoffGet(replies[stranger][0], "Success") && onDisk().Count > 0,
                "different character cannot acknowledge or retrieve paid receipt");
            Exchange(reconnect, Request(world + 1, receipt, true));
            WithClient(() =>
            {
                Call("ZoneBlueprintPurchaseDelivery", "Update");
                HandoffPump(peers, () => capturedQueries.Count == 1, "client automatically requests outstanding purchases on reconnect");
            });
            Exchange(reconnect, new ZPackage(capturedQueries.Single()));
            object recovered = replies[reconnect].Single();
            Check((string)HandoffGet(recovered, "ReceiptId") == receipt && ((byte[])HandoffGet(recovered, "BlueprintPayload")).SequenceEqual(purchase.Blueprint),
                "same buyer on a new peer recovers purchased blueprint bytes after reset and delist");
            Deliver(recovered, stranger);
            Check(capturedAcks.Count == 0 && !File.Exists(collision), "receipt response from another socket cannot create a local file");
            Deliver(recovered);
            Check(capturedAcks.Count == 1 && File.Exists(collision) && File.ReadAllText(path) == "existing buyer file",
                "successful recovery preserves same-name file and sends acknowledgement");
            File.Delete(path); // The original name becomes free before the lost ACK is retried.
            Deliver(recovered);
            Check(capturedAcks.Count == 2 && !File.Exists(path) && File.Exists(collision),
                "replayed delivery after lost ACK preserves one purchased file even across a name gap");

            Exchange(reconnect, new ZPackage(capturedAcks[0]));
            Exchange(reconnect, new ZPackage(capturedAcks[1]));
            Check(!onDisk().Cast<object>().Any(r => (string)HandoffGet(r, "Id") == receipt) && HandoffBalance() == 2,
                "repeated authenticated ACK removes receipt durably without paying seller twice");
        }
        finally
        {
            role.SetValue(null, oldRole); connection.SetValue(null, oldConnection);
            peerList.Clear(); peerList.AddRange(oldPeers);
            AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, oldLocal);
            AccessTools.Field(typeof(Player), "m_localPlayerExists").SetValue(null, oldLocal != null);
            ZNetScene.instance.Destroy(fixture);
            if (Directory.Exists(path)) Directory.Delete(path);
            foreach (string file in new[] { path, collision, Path.ChangeExtension(collision, ".png") })
                if (File.Exists(file)) File.Delete(file);
        }
    }
}
