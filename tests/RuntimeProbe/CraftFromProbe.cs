using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    private static bool failCfcLedger;
    private static bool cfcConfirmObserved;
    private static string cfcTracePath;
    private static void TraceCfcLedger(Component __instance)
    {
        File.AppendAllText(cfcTracePath, "CFC ledger write payload=" + __instance.GetComponent<ZNetView>().GetZDO().GetString("hs_store_purchase_deposit_payload", "") + "\n");
    }
    private static void FailCfcLedger()
    {
        if (failCfcLedger) throw new InvalidOperationException("Homestead ledger rollback fixture");
    }
    private static bool ObserveCfcConfirm(ref bool __result)
    {
        cfcConfirmObserved = true;
        __result = true;
        return false;
    }
    private static void ObserveCfcServerConfirm() => cfcConfirmObserved = true;

    private IEnumerator CheckCraftFrom()
    {
        Type compat = mod.GetType("Homestead.CraftFromCompat", true);
        bool loaded = (bool)compat.GetProperty("IsInstalled", Any).GetValue(null);
        Check(loaded == Environment.GetCommandLineArgs().Contains("-homestead-expect-craftfrom"), "CraftFrom installation matches the requested runtime fixture");
        if (loaded) Check((bool)compat.GetProperty("IsAvailable", Any).GetValue(null), "CFC public material contract bound");
        List<GameObject> spawned = new List<GameObject>();
        Player previous = Player.m_localPlayer;
        bool sceneEnabled = ZNetScene.instance.enabled;
        Harmony injection = new Harmony("sighsorry.Homestead.CompatibilityProbe.Cfc");
        Vector3 position = new Vector3(0, 3000, 0);
        Player player = null;
        Component target = null;
        try
        {
            // Keep native streamed-object cleanup from unloading this deliberately
            // elevated fixture during the deferred completion frame.
            ZNetScene.instance.enabled = false;
            GameObject playerPrefab = (GameObject)AccessTools.Field(typeof(Game), "m_playerPrefab").GetValue(Game.instance);
            GameObject playerObject = Instantiate(playerPrefab, position, Quaternion.identity);
            spawned.Add(playerObject);
            player = playerObject.GetComponent<Player>();
            player.SetPlayerID(Game.instance.GetPlayerProfile().GetPlayerID(), "Homestead CFC fixture");
            player.SetLocalPlayer();
            player.GetComponent<Rigidbody>().isKinematic = true;
            player.enabled = false;
            if (MessageHud.instance) MessageHud.instance.enabled = false;
            Check(player.GetPlayerID() != 0 && !player.IsDead(), "native local actor initialized");
            Container source = CfcChest("piece_chest_wood", position + Vector3.forward, player.GetPlayerID(), spawned);
            Container destination = CfcChest("piece_chest_blueprint_store_purchase", position + Vector3.right, player.GetPlayerID(), spawned);
            Container protectedSource = CfcChest("piece_chest_blackmetal_blueprint_store_payout", position + Vector3.back, player.GetPlayerID(), spawned);
            List<Container> protectedOthers = new List<Container>();
            foreach (string prefab in new[] { "piece_chest_wood_blueprint", "piece_chest_barrel_blueprint_store_price", "piece_chest_blueprint_store_purchase" })
            {
                Container excluded = CfcChest(prefab, position + Vector3.left, player.GetPlayerID(), spawned);
                protectedOthers.Add(excluded);
                foreach (MonoBehaviour behaviour in excluded.GetComponents<MonoBehaviour>())
                    if (behaviour.GetType().Assembly == mod) behaviour.CancelInvoke();
            }
            target = destination.GetComponent(mod.GetType("Homestead.ZoneBlueprintStoreChest", true));
            ((MonoBehaviour)target).CancelInvoke();
            ((MonoBehaviour)protectedSource.GetComponent(mod.GetType("Homestead.ZoneBlueprintStoreChest"))).CancelInvoke();
            ZDO state = destination.GetComponent<ZNetView>().GetZDO();
            string wood = ObjectDB.instance.GetItemPrefab("Wood").GetComponent<ItemDrop>().m_itemData.m_shared.m_name;
            Inventory bag = player.GetInventory();
            CfcConfigurePurchase(state, player.GetPlayerID(), 4);
            cfcTracePath = report;
            injection.Patch(AccessTools.Method(target.GetType(), "AddPurchaseDeposit"),
                postfix: new HarmonyMethod(typeof(Probe), nameof(TraceCfcLedger)));

            if (!loaded)
            {
                CfcAdd(bag, "Wood", 2);
                Check((bool)AccessTools.Method(target.GetType(), "TryAcceptAllPurchaseMaterialsFromPlayer").Invoke(target, new object[] { player }),
                    "manual purchase deposit remains available without CFC");
                Check(CfcDeposited(target, wood) == 2 && bag.CountItems(wood) == 0, "standalone manual ledger matches native debit");
                yield break;
            }

            bool done = false;
            string status = "";
            int paid = 0;
            Action<int, string> completed = (amount, result) => { paid = amount; status = result; done = true; };
            CfcAdd(bag, "Wood", 2);
            CfcAdd(destination.GetInventory(), "Wood", 1);
            CfcAdd(source.GetInventory(), "Wood", 5);
            CfcAdd(protectedSource.GetInventory(), "Wood", 7);
            foreach (Container excluded in protectedOthers) CfcAdd(excluded.GetInventory(), "Wood", 3);
            Check(CfcBegin(target, player, completed), "purchase deposit request starts");
            Check(!CfcBegin(target, player, completed), "duplicate target request is rejected");
            Check(!(bool)AccessTools.Method(target.GetType(), "TryAcceptAllPurchaseMaterialsFromPlayer").Invoke(target, new object[] { player }),
                "manual transfer is locked until completion");
            float deadline = Time.realtimeSinceStartup + 10f;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            Check(done && status == "committed" && paid == 3, "completion reports exact source amount");
            File.AppendAllText(report, $"CFC counts ledger={CfcDeposited(target, wood)} bag={bag.CountItems(wood)} target={destination.GetInventory().CountItems(wood)} source={source.GetInventory().CountItems(wood)} payout={protectedSource.GetInventory().CountItems(wood)}\n");
            Check(CfcDeposited(target, wood) == 4 && bag.CountItems(wood) == 0 && destination.GetInventory().CountItems(wood) == 0 &&
                source.GetInventory().CountItems(wood) == 4 && protectedSource.GetInventory().CountItems(wood) == 7,
                "destination stock plus backpack before chest, protected payout stock untouched");

            CfcConfigurePurchase(state, player.GetPlayerID(), 2);
            source.GetInventory().RemoveAll();
            CfcAdd(destination.GetInventory(), "Wood", 2);
            done = false;
            Check(CfcBegin(target, player, completed), "destination-only deposit request starts");
            deadline = Time.realtimeSinceStartup + 10f;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            Check(done && status == "empty" && paid == 0 && CfcDeposited(target, wood) == 2 && destination.GetInventory().NrOfItems() == 0,
                "zero external payment still commits destination inventory to the escrow atomically");

            CfcConfigurePurchase(state, player.GetPlayerID(), 5);
            source.GetInventory().RemoveAll();
            done = false;
            Check(CfcBegin(target, player, completed), "protected-source-only request starts");
            deadline = Time.realtimeSinceStartup + 10f;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            Check(done && status == "empty" && paid == 0 && CfcDeposited(target, wood) == 0 && protectedSource.GetInventory().CountItems(wood) == 7,
                "protected Homestead storage cannot fund another purchase");
            Check(protectedOthers.All(container => container.GetInventory().CountItems(wood) == 3),
                "plan, price, purchase and payout prefabs all remain excluded as sources");

            CfcAdd(bag, "Wood", 2);
            CfcConfigurePurchase(state, player.GetPlayerID() + 1, 5);
            done = false;
            Check(CfcBegin(target, player, completed), "wrong-buyer request reaches public validation");
            deadline = Time.realtimeSinceStartup + 10f;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            Check(done && status != "committed" && status != "empty" && CfcDeposited(target, wood) == 0 && bag.CountItems(wood) == 2,
                "wrong buyer cannot mutate inventory or ledger");

            CfcConfigurePurchase(state, player.GetPlayerID(), 5);
            injection.Patch(AccessTools.Method(target.GetType(), "AddPurchaseDeposit"),
                postfix: new HarmonyMethod(typeof(Probe), nameof(FailCfcLedger)));
            failCfcLedger = true;
            done = false;
            Check(CfcBegin(target, player, completed), "injected ledger failure request starts");
            deadline = Time.realtimeSinceStartup + 10f;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            failCfcLedger = false;
            injection.Unpatch(AccessTools.Method(target.GetType(), "AddPurchaseDeposit"), HarmonyPatchType.Postfix, injection.Id);
            Check(done && status == "failed" && CfcDeposited(target, wood) == 0 && bag.CountItems(wood) == 2,
                "exception after ledger write restores source inventory and destination ledger");

            done = false;
            Check(CfcBegin(target, player, completed), "retry after rollback starts");
            deadline = Time.realtimeSinceStartup + 10f;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            Check(done && status == "committed" && paid == 2 && CfcDeposited(target, wood) == 2 && bag.CountItems(wood) == 0,
                "partial deposit retains existing incomplete-escrow policy after rollback");

            CfcConfigurePurchase(state, player.GetPlayerID(), 1);
            CfcAdd(bag, "Wood", 1);
            injection.Patch(AccessTools.Method(target.GetType(), "ConfirmPurchase"),
                prefix: new HarmonyMethod(typeof(Probe), nameof(ObserveCfcConfirm)));
            cfcConfirmObserved = false;
            AccessTools.Method(target.GetType(), "TryConfirm").Invoke(target, new object[] { player });
            Check(!cfcConfirmObserved, "purchase confirmation waits for material completion");
            deadline = Time.realtimeSinceStartup + 10f;
            while (!cfcConfirmObserved && Time.realtimeSinceStartup < deadline) yield return null;
            Check(cfcConfirmObserved && CfcDeposited(target, wood) == 1 && bag.CountItems(wood) == 0,
                "confirmation resumes once after committed escrow, without issuing a store RPC in the fixture");
            injection.Unpatch(AccessTools.Method(target.GetType(), "ConfirmPurchase"), HarmonyPatchType.Prefix, injection.Id);

            CfcConfigurePurchase(state, player.GetPlayerID(), 1);
            CfcAdd(destination.GetInventory(), "Wood", 1);
            destination.GetInventory().GetAllItems()[0].m_customData["homestead_fixture"] = "preserve";
            AccessTools.Method(typeof(Container), "Save").Invoke(destination, null);
            CfcAdd(bag, "Wood", 1);
            done = false;
            Check(CfcBegin(target, player, completed), "special physical item does not replace a plain required resource");
            deadline = Time.realtimeSinceStartup + 10f;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            AccessTools.Method(target.GetType(), "AbsorbPurchaseInventoryMaterials").Invoke(target, null);
            Check(done && status == "committed" && CfcDeposited(target, wood) == 1 && destination.GetInventory().CountItems(wood) == 1 &&
                destination.GetInventory().GetAllItems()[0].m_customData["homestead_fixture"] == "preserve",
                "special target stack survives query, transactional absorption and automatic absorption");
            cfcConfirmObserved = false;
            injection.Patch(AccessTools.Method(mod.GetType("Homestead.ZoneBlueprintStore"), "ConfirmPurchaseLocal"),
                prefix: new HarmonyMethod(typeof(Probe), nameof(ObserveCfcServerConfirm)));
            AccessTools.Method(target.GetType(), "ConfirmPurchase").Invoke(target, new object[] { player });
            Check(!cfcConfirmObserved && destination.GetComponent<ZNetView>().IsValid() && CfcDeposited(target, wood) == 1,
                "purchase is postponed while a physical item remains, preserving the escrow and chest");
            injection.Unpatch(AccessTools.Method(mod.GetType("Homestead.ZoneBlueprintStore"), "ConfirmPurchaseLocal"), HarmonyPatchType.Prefix, injection.Id);
            destination.GetInventory().RemoveAll();

            CfcConfigurePurchase(state, player.GetPlayerID(), 1);
            Inventory aliasInventory = new Inventory("same-name prefab fixture", null, 2, 2);
            GameObject stone = ObjectDB.instance.GetItemPrefab("Stone");
            ItemDrop.ItemData alias = stone.GetComponent<ItemDrop>().m_itemData.Clone();
            alias.m_dropPrefab = stone;
            alias.m_shared = (ItemDrop.ItemData.SharedData)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(alias.m_shared, null);
            alias.m_shared.m_name = wood;
            alias.m_stack = 1;
            aliasInventory.AddItem(alias);
            object escrow = AccessTools.Method(target.GetType(), "CreatePurchaseEscrow", Type.EmptyTypes).Invoke(target, null);
            Func<ItemDrop.ItemData, bool> plain = item => (bool)Call("CraftFromCompat", "IsPlainItem", item);
            IList missingAlias = (IList)AccessTools.Method(escrow.GetType(), "GetMissingAfterInventory").Invoke(escrow, new object[] { aliasInventory, plain });
            int aliasAccepted = (int)AccessTools.Method(escrow.GetType(), "AcceptAllNeeded").Invoke(escrow, new object[] { aliasInventory, null, true });
            Check(missingAlias.Count == 1 && aliasAccepted == 0 && aliasInventory.NrOfItems() == 1 && CfcDeposited(target, wood) == 0,
                "same shared name on a different prefab neither funds nor enters an exact material deposit");

            string planPath = (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", "cfc_material_probe");
            Check(Path.GetFullPath(planPath).StartsWith(Path.GetFullPath(Paths.GameRootPath), StringComparison.OrdinalIgnoreCase),
                "blueprint fixture path stays inside isolated runtime");
            Directory.CreateDirectory(Path.GetDirectoryName(planPath));
            File.Copy(Path.Combine(Paths.GameRootPath, "probe.blueprint"), planPath, true);
            Container planChest = protectedOthers[0];
            planChest.GetInventory().RemoveAll();
            Component anchor = planChest.GetComponent(mod.GetType("Homestead.ZoneBlueprintPlanAnchor", true));
            AccessTools.Method(anchor.GetType(), "SetPlan").Invoke(anchor, new object[] { "cfc_material_probe", position, Quaternion.identity });
            var requirements = ((IEnumerable)AccessTools.Field(anchor.GetType(), "_requirements").GetValue(anchor)).Cast<object>().ToArray();
            Check(requirements.Length > 0, "actual sample blueprint produces native recipe requirements");
            object requirement = requirements[0];
            string requiredPrefab = (string)requirement.GetType().GetProperty("PrefabName").GetValue(requirement);
            string requiredName = (string)requirement.GetType().GetProperty("ItemName").GetValue(requirement);
            int requiredAmount = Math.Min(2, (int)requirement.GetType().GetProperty("Amount").GetValue(requirement));
            CfcAdd(bag, requiredPrefab, requiredAmount);
            done = false;
            Check(CfcBegin(anchor, player, completed), "actual blueprint plan begins asynchronous deposit");
            deadline = Time.realtimeSinceStartup + 10f;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            int planDeposited = (int)AccessTools.Method(anchor.GetType(), "GetDeposited").Invoke(anchor, new object[] { requiredName });
            Check(done && status == "committed" && paid == requiredAmount && planDeposited == requiredAmount && bag.CountItems(requiredName) == 0,
                "blueprint escrow and refund ledger receive exactly the native source debit");
            Check(!string.IsNullOrEmpty(planChest.GetComponent<ZNetView>().GetZDO().GetString("hs_plan_refund_payload", "")),
                "plan deposit retains its destruction refund record");
        }
        finally
        {
            failCfcLedger = false;
            injection.UnpatchSelf();
            if (target) Call("CraftFromCompat", "Cancel", target);
            foreach (GameObject instance in spawned.AsEnumerable().Reverse())
            {
                if (!instance) continue;
                ZNetView view = instance.GetComponent<ZNetView>();
                if (view && view.IsValid())
                {
                    view.GetZDO().Set("hs_store_confirmed", true);
                    view.GetZDO().Set("hs_plan_confirmed", true);
                    view.Destroy();
                }
                else Destroy(instance);
            }
            AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, previous);
            AccessTools.Field(typeof(Player), "m_localPlayerExists").SetValue(null, previous != null);
            if (ZNetScene.instance) ZNetScene.instance.enabled = sceneEnabled;
        }
    }

    private Container CfcChest(string prefab, Vector3 point, long creator, List<GameObject> spawned)
    {
        GameObject instance = Instantiate(ZNetScene.instance.GetPrefab(prefab), point, Quaternion.identity);
        spawned.Add(instance);
        instance.GetComponent<ZNetView>().GetZDO().Set(ZDOVars.s_creator, creator);
        return instance.GetComponent<Container>();
    }
    private void CfcAdd(Inventory inventory, string prefab, int amount)
    {
        GameObject source = ObjectDB.instance.GetItemPrefab(prefab);
        ItemDrop.ItemData item = source.GetComponent<ItemDrop>().m_itemData.Clone();
        item.m_dropPrefab = source;
        item.m_stack = amount;
        Check(inventory.AddItem(item), "native inventory fixture adds " + amount + " " + prefab);
    }
    private void CfcConfigurePurchase(ZDO state, long buyer, int amount)
    {
        Type itemType = mod.GetType("Homestead.ZoneBlueprintStorePriceItem", true);
        object item = Activator.CreateInstance(itemType);
        string wood = ObjectDB.instance.GetItemPrefab("Wood").GetComponent<ItemDrop>().m_itemData.m_shared.m_name;
        itemType.GetProperty("PrefabName").SetValue(item, "Wood");
        itemType.GetProperty("ItemName").SetValue(item, wood);
        itemType.GetProperty("DisplayName").SetValue(item, wood);
        itemType.GetProperty("Amount").SetValue(item, amount);
        Array items = Array.CreateInstance(itemType, 1);
        items.SetValue(item, 0);
        string payload = (string)Call("ZoneBlueprintStorePrices", "SerializePriceItems", items);
        state.Set("hs_store_mode", "buy");
        state.Set("hs_store_listing", "cfc-fixture");
        state.Set("hs_store_buyer", buyer);
        state.Set("hs_store_confirmed", false);
        state.Set("hs_store_price_payload", payload);
        state.Set("hs_store_purchase_deposit_payload", "");
    }
    private bool CfcBegin(Component target, Player player, Action<int, string> completed) =>
        (bool)AccessTools.Method(target.GetType(), "BeginCraftFromPull").Invoke(target, new object[] { player, "open", false, completed });
    private int CfcDeposited(Component target, string name) =>
        (int)AccessTools.Method(target.GetType(), "GetPurchaseDeposited").Invoke(target, new object[] { name });
}
