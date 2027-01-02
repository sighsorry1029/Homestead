using System;
using System.IO;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;

public sealed partial class Probe
{
    private void CheckChestPersistence()
    {
        var config = Chainloader.PluginInfos["sighsorry.Homestead"].Instance.Config;
        Check(!config.ContainsKey(new ConfigDefinition("07 - Blueprint", "Blueprint Chest Timeout Minutes")), "no chest timeout config is bound");
        const string name = "chest_persistence_probe";
        string path = (string)Call("ZoneBlueprintCommands", "GetPlanGhostBlueprintPath", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.Copy(Path.Combine(ProbePaths.Log, "probe.blueprint"), path);
        var instance = Instantiate(ZNetScene.instance.GetPrefab("piece_chest_wood_blueprint"), Vector3.up * 5000f, Quaternion.identity);
        var view = instance.GetComponent<ZNetView>();
        try
        {
            Type type = mod.GetType("Homestead.ZoneBlueprintPlanAnchor", true);
            var anchor = (MonoBehaviour)instance.GetComponent(type);
            anchor.CancelInvoke();
            type.GetMethod("SetPlan", Any).Invoke(anchor, new object[] { name, instance.transform.position, Quaternion.identity });
            Check(view.IsOwner() && type.GetField("_plan", Any).GetValue(anchor) != null &&
                  instance.GetComponent<Container>().GetInventory().NrOfItems() == 0, "owner loaded an empty unstarted blueprint chest");

            ZDO zdo = view.GetZDO();
            long old = DateTime.UtcNow.AddDays(-7).Ticks;
            zdo.Set("hs_chest_created_utc_ticks", old);
            zdo.Set("hs_chest_touched_utc_ticks", old);
            type.GetMethod("Tick", Any).Invoke(anchor, null);
            Check(view && view.IsValid() && ZDOMan.instance.GetZDO(zdo.m_uid) == zdo &&
                  zdo.GetLong("hs_chest_touched_utc_ticks") == old, "week-old empty chest survives owner tick without refreshing old timestamps");
        }
        finally
        {
            if (view && view.IsValid()) view.Destroy();
            File.Delete(path);
        }
    }
}
