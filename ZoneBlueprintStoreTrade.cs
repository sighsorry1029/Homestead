using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Price = Homestead.ZoneBlueprintStorePriceItem;
using Catalog = Homestead.ZoneBlueprintStoreCatalog;
using Repository = Homestead.ZoneBlueprintStoreDraftRepository;

namespace Homestead;

// One outstanding exchange per character. A purchase pins its immutable draft.
// A withdrawal moves the requested balance here until the client reports what fit.
internal sealed class StoreReservation
{
    public string Id { get; set; } = "";
    public string RequestId { get; set; } = "";
    public long World { get; set; }
    public long PlayerId { get; set; }
    public string Platform { get; set; } = "";
    public string OfferId { get; set; } = "";
    public List<Price> Items { get; set; } = [];
    public ZoneBlueprintStoreListing? Listing { get; set; }
}

internal sealed class StoreTradeRequest
{
    public string Id { get; set; } = "";
    public long World { get; set; }
    public long PlayerId { get; set; }
    public string Action { get; set; } = "";
    public string Reservation { get; set; } = "";
    public string ListingId { get; set; } = "";
    public string OfferId { get; set; } = "";
    public List<Price> Items { get; set; } = [];
    public List<int> Applied { get; set; } = [];
}

internal sealed class StoreTradeReply
{
    public string Id { get; set; } = "";
    public string Reservation { get; set; } = "";
    public string Message { get; set; } = "";
    public bool Payout { get; set; }
    public List<Price> Items { get; set; } = [];
}

internal static class ZoneBlueprintStoreTrade
{
    private const string Balance = "balance", Buy = "purchase", Withdraw = "collect", Recover = "recover", Finish = "finish";

    internal static ZoneBlueprintStoreRpcEnvelope Execute(StoreTradeRequest request, Player? player, long sender)
    {
        var reply = new StoreTradeReply { Id = request.Id };
        if (!ZoneBlueprintStoreAccess.TryResolveRequester(player, sender, out long id, out string name, out _, out _, out string reason))
            reply.Message = reason;
        else
        {
            var actor = ZoneBlueprintStoreAccess.ResolveRequesterActor(player, sender, id);
            if (request.World == 0 || request.World != ZNet.instance.GetWorldUID() || request.PlayerId != id ||
                !Guid.TryParseExact(request.Id, "N", out _) || string.IsNullOrEmpty(actor.PlatformId) ||
                sender != 0 && string.IsNullOrWhiteSpace(ZNet.instance.GetPeer(sender)?.m_socket?.GetHostName()))
                reply.Message = Text("hs_common_player_not_ready");
            else reply.Message = Process(request, reply, actor, name, sender);
        }
        return ZoneBlueprintStoreRpcTransport.CreateEnvelope(ZoneBlueprintStoreRpcType.Trade, reply);
    }

    private static string Process(StoreTradeRequest request, StoreTradeReply reply, ZoneBlueprintStoreActor actor, string name, long peer)
    {
        Catalog catalog = Repository.LoadActiveCatalog();
        var pending = catalog.Reservations.FirstOrDefault(r => r.World == request.World && r.PlayerId == actor.PlayerId);
        if (pending != null && pending.Platform != actor.PlatformId) return Text("hs_common_player_not_ready");
        if (request.Action == Finish)
        {
            // Retransmitted acknowledgements cannot credit a second sale or authorize a newer transfer.
            if (pending == null) return "";
            if (request.Reservation != pending.Id) return Text("hs_trade_pending");
            return Settle(catalog, pending, request.Applied, name);
        }
        if (pending != null)
        {
            if (request.Action != Recover && pending.RequestId != request.Id) return Text("hs_trade_pending");
            Quote(pending, reply);
            return "";
        }
        if (request.Action == Recover) return "";

        var reserve = new StoreReservation
        {
            Id = Guid.NewGuid().ToString("N"), RequestId = request.Id, World = request.World,
            PlayerId = actor.PlayerId, Platform = actor.PlatformId
        };
        if (request.Action == Balance || request.Action == Withdraw)
        {
            var balances = catalog.Balances.Where(b => actor.MatchesPlayer(b.SellerPlayerId)).ToList();
            var items = ZoneBlueprintStorePrices.CreatePayoutItems(balances.Sum(b => b.Coins), balances.SelectMany(b => b.Materials));
            if (request.Action == Balance)
            {
                reply.Items = items;
                return "";
            }
            if (request.Items == null || request.Items.Count == 0 || request.Items.Count > items.Count) return Text("hs_store_no_balance_withdraw");
            foreach (Price wanted in request.Items)
            {
                Price? stored = items.FirstOrDefault(i => SameItem(wanted, i));
                if (stored == null || wanted.Amount <= 0 || wanted.Amount > stored.Amount) return Text("hs_store_no_balance_withdraw");
                reserve.Items.Add(Copy(stored, wanted.Amount));
                stored.Amount -= wanted.Amount;
            }
            // New sales while this request is in flight may still be credited normally.
            catalog.Balances.RemoveAll(b => actor.MatchesPlayer(b.SellerPlayerId));
            ReturnBalance(catalog, reserve.PlayerId, name, items);
        }
        else if (request.Action == Buy)
        {
            if (!ZoneBlueprintPurchaseDelivery.CanRecover(peer)) return Text("hs_common_player_not_ready");
            var listing = catalog.Listings.FirstOrDefault(l => l.Active && l.ListingId == request.ListingId);
            if (listing == null) return Text("hs_store_listing_not_found");
            if (ZoneBlueprintStoreAccess.IsStoreListingOwner(listing, actor)) return Text("hs_store_use_edit_price_own_listing");
            var price = ZoneBlueprintStorePrices.GetListingPriceItems(listing);
            if (!string.IsNullOrWhiteSpace(request.OfferId))
            {
                if (!TryGetAcceptedBuyerOffer(catalog, listing.ListingId, request.OfferId,
                    actor.PlayerId, out var offer, out string error)) return error;
                reserve.OfferId = offer.OfferId;
                price = ZoneBlueprintStorePrices.NormalizePriceItems(offer.PriceItems);
            }
            if (!SameAmounts(request.Items, price)) return Text("hs_trade_changed");
            if (catalog.PendingDeliveries.Count(r => r.World == request.World && r.Buyer == actor.PlayerId && r.Platform == actor.PlatformId) >= 64)
                return Text("hs_store_purchase_inbox_full");
            if (!Repository.TryLoadBlueprintFile(listing.BlueprintFile, out var blueprint, out string reason) ||
                !ZoneBlueprintNetworkPayload.TryCreatePurchasePayload(blueprint, out _, out reason)) return reason;
            reserve.Items = price;
            // Pin seller, price and file at checkout. Do not retain a second copy of the thumbnail.
            reserve.Listing = new ZoneBlueprintStoreListing
            {
                ListingId = listing.ListingId, Name = listing.Name, SellerName = listing.SellerName,
                SellerPlayerId = listing.SellerPlayerId, SellerPlatformId = listing.SellerPlatformId,
                BlueprintFile = listing.BlueprintFile
            };
        }
        else return Text("hs_trade_changed");

        catalog.Reservations.Add(reserve);
        if (!Repository.TrySaveCatalogImmediate(catalog, out string failure)) return failure;
        Quote(reserve, reply);
        return "";
    }

    private static bool TryGetAcceptedBuyerOffer(
        ZoneBlueprintStoreCatalog catalog,
        string listingId,
        string offerId,
        long buyerPlayerId,
        out ZoneBlueprintStoreOffer offer,
        out string reason)
    {
        offer = catalog.Offers.FirstOrDefault(item =>
            string.Equals(item.ListingId, listingId, StringComparison.Ordinal) &&
            string.Equals(item.OfferId, offerId, StringComparison.Ordinal) &&
            !string.Equals(item.Status, ZoneBlueprintStoreOfferStatus.Deleted, StringComparison.Ordinal))!;
        if (offer == null)
        {
            reason = HomesteadLocalization.Text("hs_store_accepted_offer_not_found");
            return false;
        }

        if (!string.Equals(offer.Status, ZoneBlueprintStoreOfferStatus.Accepted, StringComparison.Ordinal))
        {
            reason = HomesteadLocalization.Text("hs_store_offer_not_accepted");
            return false;
        }

        if (!ZoneBlueprintStoreAccess.IsOfferBuyer(offer, buyerPlayerId))
        {
            reason = HomesteadLocalization.Text("hs_store_offer_other_buyer");
            return false;
        }

        reason = "";
        return true;
    }

    private static void Quote(StoreReservation pending, StoreTradeReply reply)
    {
        reply.Reservation = pending.Id;
        reply.Payout = pending.Listing == null;
        reply.Items = pending.Items;
    }

    private static string Settle(Catalog catalog, StoreReservation pending, List<int> amounts, string name)
    {
        if (amounts == null || amounts.Count != pending.Items.Count ||
            amounts.Where((n, i) => n < 0 || n > pending.Items[i].Amount).Any()) return Text("hs_trade_changed");
        ZoneBlueprintStoreNotification? notification = null;
        var listing = pending.Listing;
        if (listing == null)
        {
            var remainder = pending.Items.Select((item, i) => Copy(item, item.Amount - amounts[i]));
            ReturnBalance(catalog, pending.PlayerId, name, remainder);
        }
        else if (amounts.Any(n => n > 0))
        {
            if (amounts.Where((n, i) => n != pending.Items[i].Amount).Any()) return Text("hs_trade_changed");
            ZoneBlueprintStoreEconomy.CreditSeller(catalog, listing, pending.Items, incrementPurchaseCount: true);
            notification = ZoneBlueprintStoreNotifications.AddPurchaseNotification(catalog, listing, name, pending.Items, pending.OfferId);
            if (pending.OfferId.Length != 0) catalog.Offers.RemoveAll(o => o.OfferId == pending.OfferId && o.ListingId == listing.ListingId);
            catalog.PendingDeliveries.Add(new ZonePurchaseReceipt
            {
                Id = pending.Id, Paid = true, World = pending.World,
                Buyer = pending.PlayerId, Platform = pending.Platform, BlueprintFile = listing.BlueprintFile,
                Name = listing.Name, ListingId = listing.ListingId, OfferId = pending.OfferId
            });
        }
        catalog.Reservations.Remove(pending);
        if (!Repository.TrySaveCatalogImmediate(catalog, out string error)) return error;
        if (notification != null) ZoneBlueprintStoreNotifications.PushNotification(notification);
        return "";
    }

    private static void ReturnBalance(Catalog catalog, long id, string name, IEnumerable<Price> items)
    {
        var materials = items.Where(p => p.Amount > 0).ToList();
        if (materials.Count == 0) return;
        ZoneBlueprintStoreEconomy.CreditSeller(catalog, new ZoneBlueprintStoreListing { SellerPlayerId = id, SellerName = name },
            materials, incrementPurchaseCount: false);
    }

    private static bool SameItem(Price a, Price b) => a != null && b != null && a.ItemName == b.ItemName && a.PrefabName == b.PrefabName;
    private static bool SameAmounts(List<Price> a, List<Price> b) => a != null && a.Count > 0 && a.Count == b.Count &&
        a.Zip(b, (x, y) => SameItem(x, y) && x.Amount == y.Amount && x.Amount > 0).All(match => match);

    private static Price Copy(Price item, int amount) => new()
    {
        ItemName = item.ItemName, DisplayName = item.DisplayName, PrefabName = item.PrefabName, Amount = amount
    };

    private static string Text(string key) => HomesteadLocalization.Text(key);

    private static StoreTradeRequest? _request;
    private static float _retryAt;
    private static bool _checked, _needsSave;
    private static PlayerProfile? _saving;
    private static string _result = "";
    private static bool _collectedPayout;
    internal static bool Busy => _request != null;

    internal static void Reset()
    {
        _request = null;
        _checked = _needsSave = false;
        _saving = null;
        _result = "";
        _collectedPayout = false;
    }

    internal static void RequestBalance() => Begin(new StoreTradeRequest { Action = Balance });

    internal static void Exchange(string listing, string offer, List<Price> items) =>
        Begin(new StoreTradeRequest
        {
            Action = listing.Length == 0 ? Withdraw : Buy, ListingId = listing, OfferId = offer, Items = items
        });

    private static void Begin(StoreTradeRequest request)
    {
        if (_request != null || !Player.m_localPlayer || !ZNet.instance || ZNet.instance.GetWorld() == null) return;
        request.World = ZNet.instance.GetWorldUID();
        request.PlayerId = Player.m_localPlayer.GetPlayerID();
        request.Id = Guid.NewGuid().ToString("N");
        _request = request;
        Send();
    }

    internal static void Update()
    {
        if (_checked && _request == null || !Player.m_localPlayer || !ZNet.instance || ZNet.instance.GetWorld() == null) return;
        if (_request == null)
        {
            if (!ZNet.instance.IsServer() && ZNet.instance.GetServerPeer()?.IsReady() != true) return;
            if (Player.m_localPlayer.GetPlayerID() == 0 || ZNet.instance.GetWorldUID() == 0) return;
            _checked = true;
            Begin(new StoreTradeRequest { Action = Recover });
        }
        else if (_request.PlayerId != Player.m_localPlayer.GetPlayerID() || _request.World != ZNet.instance.GetWorldUID()) Reset();
        else if (Time.unscaledTime >= _retryAt) Send();
    }

    // Inventory and this receipt are serialized together by Player.Save. Do not acknowledge
    // a change until vanilla actually saves this profile. Retrying a save never moves items.
    [HarmonyPatch(typeof(PlayerProfile), nameof(PlayerProfile.Save), new Type[] { })]
    private static class ProfileSaved
    {
        private static void Postfix(PlayerProfile __instance, bool __result)
        {
            if (__result && ReferenceEquals(_saving, __instance)) _needsSave = false;
        }
    }

    // SavePlayerToDisk can return true after falling back to a local backup.
    // A backup does not make the active cloud character safe to settle.
    [HarmonyPatch(typeof(FileWriter), nameof(FileWriter.DumpCloudWriteToLocalFile), typeof(string))]
    private static class CloudSaveFallback
    {
        private static void Prefix(string __0)
        {
            if (_saving != null && __0.EndsWith(".fch", StringComparison.OrdinalIgnoreCase)) _saving = null;
        }
    }

    private static void Send()
    {
        _retryAt = Time.unscaledTime + 6f;
        if (_needsSave)
        {
            if (!Game.instance || !Player.m_localPlayer) return;
            float timer = Game.instance.m_saveTimer;
            try
            {
                _saving = Game.instance.GetPlayerProfile();
                Game.instance.SavePlayerProfile(false);
            }
            catch (Exception ex)
            {
                _needsSave = true;
                HomesteadPlugin.HomesteadLogger.LogWarning($"Store profile save pending: {ex.Message}");
            }
            finally
            {
                Game.instance.m_saveTimer = timer;
                _saving = null;
            }
            if (_needsSave)
            {
                ZoneBlueprintStoreTradeUi.Status(Text("hs_trade_save_pending"));
                return;
            }
        }
        if (_request != null)
            ZoneBlueprintStoreRpcTransport.DispatchRequest(ZoneBlueprintStoreRpcType.Trade, _request, Player.m_localPlayer);
    }

    internal static void Receive(StoreTradeReply reply)
    {
        var player = Player.m_localPlayer;
        var request = _request;
        if (request == null || request.Id != reply.Id || !player || !ZNet.instance || ZNet.instance.GetWorld() == null ||
            player.GetPlayerID() != request.PlayerId || ZNet.instance.GetWorldUID() != request.World) return;
        if (!string.IsNullOrEmpty(reply.Message))
        {
            if (request.Action == Finish || request.Action == Recover)
            {
                if (request.Action == Finish) ZoneBlueprintStoreTradeUi.Status(reply.Message);
                return;
            }
            _request = null;
            _checked = false;
            ZoneBlueprintStoreTradeUi.Status(reply.Message);
            return;
        }

        _request = null;
        string key = "sighsorry.Homestead.Trade." + request.World;
        if (request.Action == Balance)
        {
            ZoneBlueprintStoreTradeUi.ShowBalance(reply.Items);
            return;
        }
        if (request.Action == Finish)
        {
            // Retain just the most recent receipt for this world, including across a catalog backup restore.
            ZoneBlueprintPurchaseDelivery.Reset();
            var message = _result;
            bool collected = _collectedPayout;
            _result = "";
            _collectedPayout = false;
            if (collected) ZoneBlueprintStoreVisuals.PlayTradeSound();
            ZoneBlueprintStoreTradeUi.Completed(message);
            return;
        }
        if (reply.Reservation.Length == 0) return;
        if (!Guid.TryParseExact(reply.Reservation, "N", out _) || reply.Items.Count == 0) return;

        // A new session never spends or grants items on its own. Either replay the saved
        // acknowledgement, or cancel an exchange that never reached the character save.
        List<int> applied = reply.Items.Select(_ => 0).ToList();
        if (player.m_customData.TryGetValue(key, out string saved) && saved.StartsWith(reply.Reservation + ":", StringComparison.Ordinal))
        {
            string[] parts = saved.Substring(reply.Reservation.Length + 1).Split(',');
            for (int i = 0; i < applied.Count; i++)
            {
                if (parts.Length != applied.Count || !int.TryParse(parts[i], out int n) || n < 0 || n > reply.Items[i].Amount)
                {
                    // Never infer a refund or charge a second time from a corrupt receipt.
                    HomesteadPlugin.HomesteadLogger.LogError($"Invalid saved store receipt {reply.Reservation}. Keeping the reservation.");
                    ZoneBlueprintStoreTradeUi.Status(Text("hs_trade_pending"));
                    return;
                }
                applied[i] = n;
            }
        }
        else if (request.Action != Recover && reply.Payout == (request.Action == Withdraw) &&
                 SameAmounts(request.Items, reply.Items) && !player.IsDead() && !player.InCutscene())
        {
            var bag = player.GetInventory();
            if (reply.Payout)
            {
                for (int i = 0; i < applied.Count; i++) applied[i] = Give(bag, reply.Items[i]);
            }
            else if (Pay(bag, reply.Items)) applied = reply.Items.Select(i => i.Amount).ToList();

            if (applied.Any(n => n > 0))
            {
                player.m_customData[key] = reply.Reservation + ":" + string.Join(",", applied);
                _needsSave = true;
                // Wait for a successful Finish. Replayed receipts never grant items here.
                _collectedPayout = reply.Payout;
            }
        }

        if (request.Action != Recover)
        {
            var moved = reply.Items.Select((item, i) => Copy(item, applied[i])).Where(i => i.Amount > 0).ToList();
            _result = moved.Count == 0 ? Text(reply.Payout ? "hs_trade_full" : "hs_trade_missing")
                : reply.Payout ? HomesteadLocalization.Format("hs_trade_collected", ZoneBlueprintStorePrices.FormatPrice(moved))
                : Text("hs_trade_paid");
        }
        Begin(new StoreTradeRequest { Action = Finish, Reservation = reply.Reservation, Applied = applied });
    }

    private static bool Eligible(ItemDrop.ItemData item, Price price) =>
        item.m_stack > 0 && item.m_shared.m_name == price.ItemName && item.m_dropPrefab &&
        Utils.GetPrefabName(item.m_dropPrefab) == price.PrefabName && !item.m_equipped &&
        item.m_quality <= 1 && item.m_customData.Count == 0;

    internal static int Available(Inventory bag, Price price) => bag.GetAllItems()
        .Where(item => Eligible(item, price)).Sum(item => item.m_stack);

    private static bool Pay(Inventory bag, List<Price> items)
    {
        var plan = new List<(ItemDrop.ItemData Item, int Amount)>();
        foreach (Price price in items)
        {
            int left = price.Amount;
            foreach (var item in bag.GetAllItems())
            {
                if (!Eligible(item, price)) continue;
                int take = Math.Min(item.m_stack, left);
                plan.Add((item, take));
                left -= take;
                if (left == 0) break;
            }
            if (left != 0) return false;
        }
        // Inventory callbacks may reject a later stack. Restore only the stacks touched by this payment.
        var undo = new List<(ItemDrop.ItemData Item, int Stack)>();
        try
        {
            foreach (var (item, amount) in plan)
            {
                if (!bag.GetAllItems().Contains(item) || item.m_stack < amount) throw new InvalidOperationException("Inventory changed");
                undo.Add((item, item.m_stack));
                if (!bag.RemoveItem(item, amount) ||
                    (bag.GetAllItems().Contains(item) ? item.m_stack : 0) != undo[undo.Count - 1].Stack - amount)
                    throw new InvalidOperationException("Payment rejected");
            }
            return true;
        }
        catch (Exception ex)
        {
            foreach (var (item, stack) in undo)
            {
                item.m_stack = stack;
                if (!bag.GetAllItems().Contains(item)) bag.GetAllItems().Add(item);
            }
            try { HomesteadGameAccess.InventoryChanged(bag); }
            catch (Exception callback) { HomesteadPlugin.HomesteadLogger.LogWarning(callback.Message); }
            HomesteadPlugin.HomesteadLogger.LogWarning($"Store payment cancelled: {ex.Message}");
            return false;
        }
    }

    private static int Give(Inventory bag, Price price)
    {
        long Count() => bag.GetAllItems().Where(i => i.m_shared.m_name == price.ItemName).Sum(i => (long)i.m_stack);
        long before = Count();
        try
        {
            GameObject? prefab = ZoneBlueprintStoreVisuals.FindItemPrefab(price.PrefabName);
            if (!prefab || !prefab.TryGetComponent<ItemDrop>(out var drop) || drop.m_itemData.m_shared.m_name != price.ItemName) return 0;
            int limit = bag.GetWidth() * bag.GetHeight() + 1;
            int stack = Math.Max(1, drop.m_itemData.m_shared.m_maxStackSize);
            for (int left = price.Amount; left > 0 && limit-- > 0;)
            {
                int n = Math.Min(stack, left);
                if (!bag.AddItem(prefab, n)) break;
                left -= n;
            }
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Store payout interrupted: {ex.Message}");
        }
        // Vanilla can merge part of a stack then return false. Mod callbacks can also
        // throw after insertion. Only acknowledge the amount actually received.
        return (int)Math.Min(price.Amount, Math.Max(0L, Count() - before));
    }
}
