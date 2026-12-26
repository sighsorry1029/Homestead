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
    private IEnumerator CheckCraftFrom()
    {
        Type compat = mod.GetType("Homestead.CraftFromCompat", true);
        bool loaded = (bool)compat.GetProperty("IsInstalled", Any).GetValue(null);
        Check(loaded == Environment.GetCommandLineArgs().Contains("-homestead-expect-craftfrom"), "CraftFrom installation matches the requested runtime fixture");
        if (loaded) Check((bool)compat.GetProperty("IsAvailable", Any).GetValue(null), "CFC public material contract bound");
        bool azu = BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("Azumatt.AzuCraftyBoxes");
        Check(azu == Environment.GetCommandLineArgs().Contains("-homestead-expect-azu"), "AzuCraftyBoxes installation matches the requested runtime fixture");
        List<GameObject> spawned = new List<GameObject>();
        Player previous = Player.m_localPlayer;
        bool sceneEnabled = ZNetScene.instance.enabled;
        Vector3 position = new Vector3(0, 3000, 0);
        Player player = previous;
        Component target = null;
        try
        {
            if (player)
            {
                // Keep the live client and its InventoryGui together. Replacing
                // the local player mid-scene destroys the previous actor.
                player.SetGodMode(true);
                player.SetGhostMode(true);
                if (ZoneSystem.instance.GetLocationIcon("StartTemple", out var spawn))
                {
                    player.TeleportTo(new Vector3(spawn.x, 100f, spawn.z + 15f), Quaternion.identity, true);
                    float landing = Time.realtimeSinceStartup + 30f;
                    while ((player.IsTeleporting() || !player.IsOnGround()) && Time.realtimeSinceStartup < landing)
                        yield return null;
                }
                position = player.transform.position;
            }
            else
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
            }
            Check(player.GetPlayerID() != 0 && !player.IsDead(), "native local actor initialized");
            Inventory bag = player.GetInventory();
            string planPath = (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", "cfc_material_probe");
            Check(ProbePaths.InSave(planPath), "blueprint fixture path stays inside isolated save directory");
            Directory.CreateDirectory(Path.GetDirectoryName(planPath));
            File.Copy(Path.Combine(ProbePaths.Log, "probe.blueprint"), planPath, true);
            Container planChest = CfcChest("piece_chest_wood_blueprint", position + Vector3.right, player.GetPlayerID(), spawned);
            planChest.GetInventory().RemoveAll();
            Component anchor = planChest.GetComponent(mod.GetType("Homestead.ZoneBlueprintPlanAnchor", true));
            target = anchor;
            ((MonoBehaviour)anchor).CancelInvoke();
            AccessTools.Method(anchor.GetType(), "SetPlan").Invoke(anchor, new object[] { "cfc_material_probe", position + Vector3.up * 15, Quaternion.identity });
            var requirements = ((IEnumerable)AccessTools.Field(anchor.GetType(), "_requirements").GetValue(anchor)).Cast<object>().ToArray();
            Check(requirements.Length > 0, "actual sample blueprint produces native recipe requirements");
            object requirement = requirements[0];
            string requiredPrefab = (string)requirement.GetType().GetProperty("PrefabName").GetValue(requirement);
            string requiredName = (string)requirement.GetType().GetProperty("ItemName").GetValue(requirement);
            const int carried = 2, stored = 5;
            Check((int)requirement.GetType().GetProperty("Amount").GetValue(requirement) > carried + stored,
                "fixture stays underfunded after collection");
            var source = CfcChest("piece_chest_wood", position + Vector3.left, player.GetPlayerID(), spawned);
            source.GetInventory().RemoveAll();
            CfcAdd(source.GetInventory(), requiredPrefab, stored);
            CfcAdd(bag, requiredPrefab, carried);
            int Deposited() => (int)AccessTools.Method(anchor.GetType(), "GetDeposited").Invoke(anchor, new object[] { requiredName });
            int Stored() => source.GetInventory().CountItems(requiredName);
            yield return new WaitForSeconds(.5f);
            if (InventoryGui.instance)
            {
                planChest.Interact(player, false, false);
                float until = Time.realtimeSinceStartup + 5f;
                while (!planChest.IsInUse() && Time.realtimeSinceStartup < until) yield return null;
                Check(planChest.IsInUse(), "ordinary interaction opened the material chest");
                InventoryGui.instance.Hide();
                yield return new WaitForSeconds(.5f);
                Check(!planChest.IsInUse() && bag.CountItems(requiredName) == carried && Stored() == stored && Deposited() == 0,
                    "opening and closing leaves both sources and the balance unchanged");
            }
            if (loaded || azu)
            {
                Check((bool)AccessTools.Method(anchor.GetType(), "TryConfirm").Invoke(anchor, new object[] { player }),
                    "manual confirmation starts with a real construction permit");
                bool Busy() => (bool)AccessTools.Field(anchor.GetType(), "_confirmInProgress").GetValue(anchor);
                float deadline = Time.realtimeSinceStartup + 15f;
                while (Busy() && Time.realtimeSinceStartup < deadline) yield return null;
                Check(!Busy() && !(bool)Call("CraftFromCompat", "IsBusy", anchor), "confirmation released the material request");
                Check(Stored() < stored, "confirmation collected from the nearby wood chest");
            }
            else
            {
                Check((bool)AccessTools.Method(anchor.GetType(), "TryAcceptAllFromPlayer").Invoke(anchor, new object[] { player }),
                    "manual plan deposit remains available without a material provider");
                Check(Stored() == stored, "manual deposit left the nearby chest unchanged");
            }
            Check(Deposited() == carried + stored - Stored() && bag.CountItems(requiredName) == 0,
                $"blueprint received exactly the source debit (bag {carried}, nearby {stored - Stored()})");
            Check(!string.IsNullOrEmpty(planChest.GetComponent<ZNetView>().GetZDO().GetString("hs_plan_refund_payload", "")),
                "plan deposit retains its destruction refund record");
        }
        finally
        {
            if (target) Call("CraftFromCompat", "Cancel", target);
            foreach (GameObject instance in spawned.AsEnumerable().Reverse())
            {
                if (!instance) continue;
                ZNetView view = instance.GetComponent<ZNetView>();
                if (view && view.IsValid())
                {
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
}
