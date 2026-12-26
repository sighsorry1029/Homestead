// Opt-in extension to the isolated GameTest Pair host. Does not ship in Homestead.
// Run in a fresh PowerShell: $env:CustomAfterMicrosoftCommonTargets = (Resolve-Path tests/StorePair.targets).Path
// .\GameTest\Run.ps1 -Mode Pair
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ValheimGameTest;

[BepInPlugin("local.homestead.store", "Homestead store probe", "1.0.0")]
[BepInDependency("local.valheimtest.smoke")]
[BepInDependency("sighsorry.Homestead")]
public sealed class StorePair : BaseUnityPlugin
{
    private void Awake()
    {
        if (SmokeHost.Pair == null) return;
        var patches = new Harmony("local.homestead.store");
        if (SmokeHost.Server && SmokeHost.Pair != null)
            patches.Patch(AccessTools.Method(typeof(ZSocket2), "GetHostName"),
                postfix: new HarmonyMethod(typeof(StorePair), nameof(LocalPeerName)));
        patches.Patch(AccessTools.Method(typeof(SmokeHost), "Run"),
            postfix: new HarmonyMethod(typeof(StorePair), nameof(Insert)));
        patches.Patch(AccessTools.Method(T("ZoneBlueprintStoreVisuals"), "PlayTradeSound"),
            postfix: new HarmonyMethod(typeof(StorePair), nameof(TradeSound)));
        if (!SmokeHost.Server)
            patches.Patch(AccessTools.Method(T("ZoneBlueprintStoreRpcTransport"), "HandlePurchasedBlueprint"),
                prefix: new HarmonyMethod(typeof(StorePair), nameof(RememberDelivery)));
    }

    private static int soundRequests;
    private static object delivery;
    private static void RememberDelivery(object __0) => delivery = __0;
    private static void TradeSound()
    {
        soundRequests++;
        var root = (GameObject)AccessTools.Property(T("HomesteadUi"), "CustomGUIFront").GetValue(null);
        var source = root ? root.GetComponents<AudioSource>().FirstOrDefault(IsCoinSound) : null;
        SmokeHost.Log($"Trade cue {soundRequests} clip={source?.clip?.name} playing={source && source.isPlaying} volume={source?.volume:F3} bypassReverb={source?.bypassReverbZones}");
    }

    private static bool IsCoinSound(AudioSource source) => source.clip && source.clip.name is
        "Pickup_Coins01" or "Pickup_Coins02" or "Pickup_Coins03" or "Pickup_Coins04";

    // CustomSocket reports an IP address. Give this isolated loopback peer the
    // same platform identity as the GameTest client so normal placement can run.
    private static void LocalPeerName(ref string __result)
    {
        if (ZNet.m_onlineBackend == OnlineBackendType.CustomSocket && __result == "127.0.0.1")
            __result = new Splatform.PlatformUserID("Local", 1200UL).ToString();
    }


    private const string Repository = "ZoneBlueprintStoreDraftRepository";
    private const string Trade = "ZoneBlueprintStoreTrade";
    private const string Ui = "ZoneBlueprintStoreTradeUi";
    private const string Name = "pair_store_test";
    private static Type T(string type) => AccessTools.TypeByName("Homestead." + type);
    private static object Call(string type, string method, params object[] args) => AccessTools.Method(T(type), method).Invoke(null, args);
    private static object Get(object obj, string property) => AccessTools.Property(obj.GetType(), property).GetValue(obj);
    private static IList List(object obj, string property) => (IList)Get(obj, property);
    private static object Field(string type, string field) => AccessTools.Field(T(type), field).GetValue(null);
    private static object Make(string type, params (string key, object value)[] fields)
    {
        var obj = Activator.CreateInstance(T(type));
        foreach (var (key, value) in fields) AccessTools.Property(T(type), key).SetValue(obj, value);
        return obj;
    }
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception("Store: " + message);
        SmokeHost.Log("PASS " + message);
    }

    // Withhold the first settlement after character save. Force the next request
    // to reload the persisted reservation instead of relying on the in-memory clone.
    private static bool interrupted;
    private static bool InterruptOnce(object __0, ref string __result)
    {
        if (interrupted || (string)Get(__0, "Action") != "finish") return true;
        interrupted = true;
        __result = "probe: settlement withheld";
        AccessTools.Field(T(Repository), "_catalogCacheLoaded").SetValue(null, false);
        SmokeHost.Log("Withheld first settlement");
        return false;
    }

    private static void Insert(ref IEnumerator __result) => __result = Run(__result);

    private static IEnumerator Run(IEnumerator original)
    {
        bool tested = false;
        while (original.MoveNext())
        {
            yield return original.Current;
            if (tested) continue;
            if (SmokeHost.Server)
            {
                if (!ZNet.instance || ZDOMan.instance == null) continue;
                var peer = ZNet.instance.GetPeers().FirstOrDefault(p => p.IsReady() && !p.m_characterID.IsNone());
                if (peer == null) continue;
                var id = ZDOMan.instance.GetZDO(peer.m_characterID)?.GetLong(ZDOVars.s_playerID) ?? 0;
                if (id == 0) continue;
                Seed(id);
                tested = true;
            }
            else if (original.Current is WaitForSeconds && Player.m_localPlayer)
            {
                tested = true;
                var probe = Test();
                while (probe.MoveNext()) yield return probe.Current;
            }
        }
        Check(tested, "Store pair ran");
        Check(ZNetScene.instance.GetPrefab("piece_chest_wood_blueprint") &&
              !ZNetScene.instance.GetPrefab("piece_chest_barrel_blueprint_store_price") &&
              !ZNetScene.instance.GetPrefab("piece_chest_blueprint_store_purchase") &&
              !ZNetScene.instance.GetPrefab("piece_chest_blackmetal_blueprint_store_payout"),
              "Construction chest registered and all three obsolete store prefabs absent");
        if (!SmokeHost.Server) yield break;
        Check(soundRequests == 0, "No trade audio on the dedicated server");
        var catalog = Call(Repository, "LoadCatalogSnapshot");
        Check(interrupted, "Simulated an interrupted settlement");
        var balance = List(catalog, "Balances").Cast<object>().Single(b => (long)Get(b, "SellerPlayerId") == 7100L);
        Check((int)Get(List(balance, "Materials")[0], "Amount") == 4 && (int)Get(List(catalog, "Listings")[0], "PurchaseCount") == 2 &&
            List(catalog, "Offers").Count == 0, "One regular sale and one accepted offer credited exactly once");
        Check(List(catalog, "Reservations").Count == 0 && List(catalog, "PendingDeliveries").Count == 0,
            "No pending inventory exchange or undelivered file");
    }

    private static void Seed(long id)
    {
        new Harmony("local.homestead.store.failure").Patch(AccessTools.Method(T(Trade), "Process"),
            prefix: new HarmonyMethod(typeof(StorePair), nameof(InterruptOnce)));
        var file = Call("ZoneBlueprintFileFormat", "Deserialize",
            "#Name:" + Name + "\n#Pieces\nwood_floor;Building;0;0;0;0;0;0;1;\"\";1;1;1\n", Name);
        var draft = Call(Repository, "CreateDraft", Name, file);
        var listing = Make("ZoneBlueprintStoreListing", ("ListingId", Get(draft, "ListingId")), ("Name", Name),
            ("SellerName", "Test seller"), ("SellerPlayerId", 7100L), ("BlueprintFile", Get(draft, "BlueprintFile")), ("EntryCount", 1));
        var wood = ObjectDB.instance.GetItemPrefab("Wood").GetComponent<ItemDrop>().m_itemData;
        List(listing, "PriceItems").Add(Make("ZoneBlueprintStorePriceItem", ("PrefabName", "Wood"),
            ("ItemName", wood.m_shared.m_name), ("DisplayName", wood.m_shared.m_name), ("Amount", 3)));
        var catalog = Call(Repository, "LoadCatalogForEdit");
        List(catalog, "Listings").Add(listing);
        var offer = Make("ZoneBlueprintStoreOffer", ("ListingId", Get(listing, "ListingId")), ("OfferId", "pair_discount"),
            ("BuyerPlayerId", id), ("BuyerName", "Client"), ("Status", "Accepted"));
        List(offer, "PriceItems").Add(Make("ZoneBlueprintStorePriceItem", ("PrefabName", "Wood"),
            ("ItemName", wood.m_shared.m_name), ("DisplayName", wood.m_shared.m_name), ("Amount", 1)));
        List(catalog, "Offers").Add(offer);
        List(catalog, "Balances").Add(Make("ZoneBlueprintStoreBalance", ("SellerPlayerId", id), ("SellerName", "Client"), ("Coins", 17)));
        Call(Repository, "SaveCatalog", catalog, true);
        SmokeHost.Log("Store seed ready");
    }

    private static IEnumerator Test()
    {
        bool Busy() => (bool)AccessTools.Property(T(Trade), "Busy").GetValue(null);
        var bag = Player.m_localPlayer.GetInventory();
        int Count(string name) => bag.GetAllItems().Where(i => i.m_dropPrefab && i.m_dropPrefab.name == name).Sum(i => i.m_stack);
        void Add(string prefab, int n)
        {
            var go = ObjectDB.instance.GetItemPrefab(prefab);
            var item = go.GetComponent<ItemDrop>().m_itemData.Clone();
            item.m_dropPrefab = go;
            item.m_stack = n;
            if (!bag.AddItem(item)) throw new Exception("Fixture add " + prefab);
        }

        Add("Wood", 5);
        int wood = Count("Wood");
        float deadline = Time.realtimeSinceStartup + 20;
        while (Busy() && Time.realtimeSinceStartup < deadline) yield return null;
        Check(!Busy(), "Login reconciled outstanding transfers");
        Call("ZoneBlueprintStore", "Open");
        var listings = (IList)Field("ZoneBlueprintStoreUi", "_listings");
        while (listings.Count == 0 && Time.realtimeSinceStartup < deadline)
        {
            yield return null;
            listings = (IList)Field("ZoneBlueprintStoreUi", "_listings");
        }
        Check(listings.Count == 1, "Real server listing arrived");
        Call("ZoneBlueprintStoreUi", "PrimaryAction", 0);
        Check(Count("Wood") == wood, "Opening checkout does not buy");
        var price = List(listings[0], "PriceItems")[0];
        AccessTools.Property(price.GetType(), "Amount").SetValue(price, 1);
        Call(Ui, "Submit", -1);
        yield return new WaitForSeconds(1);
        while (Busy() && Time.realtimeSinceStartup < deadline) yield return null;
        Check(!Busy() && Count("Wood") == wood, "Incorrect quoted price rejected without debit");
        AccessTools.Property(price.GetType(), "Amount").SetValue(price, 3);
        Call(Ui, "Submit", -1);
        Call(Ui, "Submit", -1);
        while (Count("Wood") == wood && Time.realtimeSinceStartup < deadline) yield return null;
        yield return new WaitForSeconds(1f);
        Check(Busy() && Count("Wood") == wood - 3 && !(bool)Field(Trade, "_needsSave"), "Client saved before settlement");
        Check(soundRequests == 0, "No completion cue for rejection or unsettled payment");
        Call(Ui, "Close");
        Call(Trade, "Reset");
        yield return null;
        string path = (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", Name);
        deadline = Time.realtimeSinceStartup + 24;
        while ((Busy() || !File.Exists(path)) && Time.realtimeSinceStartup < deadline) yield return null;
        Check(Count("Wood") == wood - 3 && !Busy() && File.Exists(path), "Recovery after double submit charged once and delivered blueprint");
        Check(soundRequests == 1, "First saved delivery triggered one cue");
        var root = (GameObject)AccessTools.Property(T("HomesteadUi"), "CustomGUIFront").GetValue(null);
        var source = root.GetComponents<AudioSource>().Single(IsCoinSound);
        Check(!source.playOnAwake && !source.loop && source.spatialBlend == 0 && source.outputAudioMixerGroup.name == "GUI" &&
            Mathf.Approximately(source.volume, .5f) && source.pitch >= .9f && source.pitch <= 1f,
            "Bundled one-shot clip routed to the 2D GUI mixer");
        Call("ZoneBlueprintStoreRpcTransport", "HandlePurchasedBlueprint", delivery);
        Check(soundRequests == 1, "Replayed delivery did not repeat the cue");
        var coin = ObjectDB.instance.GetItemPrefab("Coins").GetComponent<ItemDrop>().m_itemData;
        Add("Coins", coin.m_shared.m_maxStackSize - 2);
        while (bag.HaveEmptySlot()) Add("Stone", 50);
        int coins = Count("Coins");
        Call(Ui, "OpenWithdraw");
        deadline = Time.realtimeSinceStartup + 20;
        while (Busy() && Time.realtimeSinceStartup < deadline) yield return null;
        Check(((IList)Field(Ui, "_items")).Count == 1, "Read server balance");
        Check(soundRequests == 1, "Balance lookup was silent");
        Call(Ui, "Submit", -1);
        while (Busy() && Time.realtimeSinceStartup < deadline) yield return null;
        Check(Count("Coins") == coins + 2 && (int)Get(((IList)Field(Ui, "_items"))[0], "Amount") == 15,
            "Full bag took two coins and retained fifteen on server");
        Check(soundRequests == 2, "One cue for partial collection");
        Call(Ui, "Submit", 0);
        while (Busy() && Time.realtimeSinceStartup < deadline) yield return null;
        Check(Count("Coins") == coins + 2 && (int)Get(((IList)Field(Ui, "_items"))[0], "Amount") == 15, "No space loses nothing");
        Check(soundRequests == 2, "No collection cue when nothing fit");
        bag.RemoveItem(bag.GetAllItems().First(i => i.m_dropPrefab.name == "Stone"));
        Call(Ui, "Submit", 0);
        while (Busy() && Time.realtimeSinceStartup < deadline) yield return null;
        Check(!Busy() && Count("Coins") == coins + 17 && ((IList)Field(Ui, "_items")).Count == 0, "Collected remainder exactly once");
        Check(soundRequests == 3, "One cue for the rest of the proceeds");
        Call(Ui, "Close");

        const string offers = "ZoneBlueprintStoreOffersUi";
        Call(offers, "Open", Get(listings[0], "ListingId"), Name);
        deadline = Time.realtimeSinceStartup + 24;
        while (((IList)Field(offers, "_offers")).Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;
        Call(offers, "Buy", 0);
        Check((string)Field(Ui, "_offer") == "pair_discount" && (int)Get(((IList)Field(Ui, "_items"))[0], "Amount") == 1,
            "Accepted offer uses its own checkout price");
        Call(Ui, "Submit", -1);
        while ((Busy() || Directory.GetFiles(Path.GetDirectoryName(path), Name + "*.blueprint").Length < 2)
               && Time.realtimeSinceStartup < deadline) yield return null;
        Check(!Busy() && Count("Wood") == wood - 4 && Directory.GetFiles(Path.GetDirectoryName(path), Name + "*.blueprint").Length == 2,
            "Offer delivered a separate copy for exactly one wood");
        Check(soundRequests == 4, "Accepted offer triggered one additional purchase cue");
        Call(offers, "Close");
    }
}
