using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    private static bool failChestActivityTouch;

    private static void FailChestActivityTouch()
    {
        if (!failChestActivityTouch) return;
        failChestActivityTouch = false;
        throw new InvalidOperationException("Chest activity touch fixture");
    }

    private void CheckChestInventoryActivity()
    {
        const string touchedKey = "hs_chest_touched_utc_ticks";
        var injection = new Harmony("sighsorry.Homestead.CompatibilityProbe.ChestActivity");
        injection.Patch(mod.GetType("Homestead.ZoneBlueprintChestLifecycle", true).GetMethod("Touch", Any),
            prefix: new HarmonyMethod(typeof(Probe), nameof(FailChestActivityTouch)));
        try
        {
            foreach (string prefabName in new[] { "piece_chest_wood_blueprint", "piece_chest_blueprint_store_purchase" })
            {
                GameObject instance = Instantiate(ZNetScene.instance.GetPrefab(prefabName), Vector3.up * 5000f, Quaternion.identity);
                var view = instance.GetComponent<ZNetView>();
                Container container = instance.GetComponent<Container>();
                Type type = mod.GetType(prefabName == "piece_chest_wood_blueprint"
                    ? "Homestead.ZoneBlueprintPlanAnchor" : "Homestead.ZoneBlueprintStoreChest", true);
                var chest = (MonoBehaviour)instance.GetComponent(type);
                chest.CancelInvoke();
                Inventory inventory = container.GetInventory();
                ZDO zdo = view.GetZDO();
                MethodInfo observe = type.GetMethod("TouchWhenInventoryChanged", Any);
                FieldInfo containerField = type.GetField("_container", Any);
                void ResetObservation()
                {
                    // Run identical behavior cases against the captured baseline
                    // and the nullable-state implementation.
                    FieldInfo hasSignature = type.GetField("_hasInventorySignature", Any);
                    if (hasSignature != null) hasSignature.SetValue(chest, false);
                    else type.GetField("_lastInventorySignatureHash", Any).SetValue(chest, null);
                }
                void Observe(string label, bool shouldTouch)
                {
                    zdo.Set(touchedKey, 1L);
                    observe.Invoke(chest, null);
                    long touched = zdo.GetLong(touchedKey, 0L);
                    Check(shouldTouch ? touched > 1L : touched == 1L,
                        prefabName + " activity: " + label);
                }
                try
                {
                    Check(view.IsOwner(), prefabName + " activity fixture owns its ZDO");
                    Observe("first observation preserves expiry", false);
                    Observe("unchanged empty inventory preserves expiry", false);
                    var wood = ObjectDB.instance.GetItemPrefab("Wood").GetComponent<ItemDrop>().m_itemData.Clone();
                    wood.m_stack = 1;
                    Check(inventory.AddItem(wood), prefabName + " activity fixture adds native item");
                    Observe("new material refreshes expiry", true);
                    Observe("unchanged material does not touch again", false);
                    wood.m_stack++;
                    Observe("stack change refreshes expiry", true);
                    ResetObservation();
                    wood.m_stack++;
                    Observe("reset establishes a new baseline without touch", false);
                    containerField.SetValue(chest, null);
                    Observe("inventory becoming unavailable touches once", true);
                    Observe("unchanged null inventory preserves expiry", false);
                    ResetObservation();
                    Observe("first null inventory preserves expiry", false);
                    containerField.SetValue(chest, container);
                    Observe("inventory returning refreshes expiry", true);
                    wood.m_stack++;
                    failChestActivityTouch = true;
                    bool failedAsExpected = false;
                    try { Observe("injected failure", true); }
                    catch (TargetInvocationException ex) { failedAsExpected = ex.InnerException is InvalidOperationException; }
                    Check(failedAsExpected && !failChestActivityTouch, prefabName + " activity reaches injected touch failure");
                    Observe("touch failure retains the observed signature", false);
                }
                finally
                {
                    failChestActivityTouch = false;
                    containerField.SetValue(chest, container);
                    inventory.RemoveAll();
                    view.Destroy();
                }
            }
        }
        finally { injection.UnpatchSelf(); }
    }
}
