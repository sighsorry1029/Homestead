using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed partial class Probe
{
    // Only substitute input reads in Homestead, never in Unity's global input API.
    private static bool PreviewClick(int button) => button == 0;
    private static IEnumerable<CodeInstruction> ClickPreview(IEnumerable<CodeInstruction> instructions) =>
        instructions.MethodReplacer(AccessTools.Method(typeof(Input), "GetMouseButtonDown", new[] { typeof(int) }),
            AccessTools.Method(typeof(Probe), nameof(PreviewClick)));

    private static bool FixedAreaAim(ref Vector3 point, ref bool __result)
    {
        point = new Vector3(0f, 5000f, 0f);
        __result = true;
        return false;
    }

    private IEnumerator CheckAreaSavePanel(Player player, Piece wall)
    {
        Type type = mod.GetType("Homestead.ZoneBlueprintSaveTool", true);
        Check((bool)type.GetProperty("IsActive", Any).GetValue(null),
            "Area Save tool selected");
        yield return null;
        Check(!TextInput.IsVisible() && !ZCursor.IsRequested, "Area Save starts with gameplay controls");
        var tool = type.GetField("_instance", Any).GetValue(null);
        Vector3 pos = new(0f, 5000f, 0f);
        ZDO wood = ZDOMan.instance.CreateNewZDO(pos, "woodwall".GetStableHashCode());
        wood.SetPrefab("woodwall".GetStableHashCode());
        wood.Set(ZDOVars.s_creator, player.GetPlayerID());
        object area = Activator.CreateInstance(mod.GetType("Homestead.ZoneAreaSelection", true), pos, 8f, 8f, 0f);
        void Pick() => type.GetMethod("CompleteSelection", Any).Invoke(tool, new object[] { player, area, new List<ZDO> { wood } });
        var input = new Harmony("Homestead.RuntimeProbe.AreaSaveInput");
        void Press(KeyCode key)
        {
            var late = type.GetMethod("LateUpdate", Any);
            try
            {
                stepKey = key;
                input.Patch(late, transpiler: new HarmonyMethod(typeof(Probe),
                    key == KeyCode.Mouse0 ? nameof(ClickPreview) : nameof(StepKeys)));
                late.Invoke(tool, null);
            }
            finally { stepKey = KeyCode.None; input.UnpatchSelf(); }
        }

        Pick();
        Press(KeyCode.Mouse0);
        GameObject preview = GameObject.Find("HomesteadBlueprintHeldPreview");
        Check(preview && !GameObject.Find("HomesteadBlueprintSavePanel") && !TextInput.IsVisible() && !ZCursor.IsRequested,
            "Area Save pick click leaves the preview under gameplay control");
        var controller = type.GetField("_areaTool", Any).GetValue(tool);
        Vector3 Offset() => (Vector3)controller.GetType().GetProperty("HorizontalOffset").GetValue(controller);
        float Height() => (float)controller.GetType().GetProperty("HeightOffset").GetValue(controller);
        try
        {
            input.Patch(AccessTools.Method(mod.GetType("Homestead.ZoneAreaToolShared"), "TryGetAimPoint"),
                prefix: new HarmonyMethod(typeof(Probe), nameof(FixedAreaAim)));
            input.Patch(AccessTools.Method(controller.GetType(), "HandleScroll"),
                transpiler: new HarmonyMethod(typeof(Probe), nameof(BlueprintWheelInput)));
            foreach (var (owner, method) in new[] { ("ZonePlacementInput", "ApplyOffset"), ("ZonePlacementOffset", "GetArrowKeyLocalNudge") })
                input.Patch(AccessTools.Method(mod.GetType("Homestead." + owner), method),
                    transpiler: new HarmonyMethod(typeof(Probe), nameof(StepKeys)));
            yield return new WaitForSecondsRealtime(0.5f);
            var hud = GameObject.Find("HomesteadUnifiedStatusHud").GetComponent<TMPro.TextMeshProUGUI>();
            Check(hud.text.Contains((string)Call("HomesteadLocalization", "Text", "hs_blueprint_open_save")),
                "Area Save HUD explains how to open the save panel");
            stepKey = KeyCode.RightArrow;
            stepModifier = KeyCode.PageUp;
            rotationScroll = 1f;
            yield return null;
        }
        finally
        {
            stepKey = stepModifier = KeyCode.None;
            rotationScroll = 0f;
            input.UnpatchSelf();
        }
        type.GetMethod("UpdateSelectionPreview", Any).Invoke(tool, null);
        Vector3 offset = Offset();
        float height = Height();
        Quaternion rotation = preview.transform.rotation;
        Check(offset.x > 0f && height > 0f && Quaternion.Angle(rotation, Quaternion.identity) > 0f,
            "Area Save preview accepts arrow, PageUp and wheel before naming");
        Press(KeyCode.Mouse0);
        yield return null;
        yield return null;
        GameObject panel = GameObject.Find("HomesteadBlueprintSavePanel");
        InputField field = panel.GetComponentInChildren<InputField>();
        Button ButtonByKey(string key) => panel.GetComponentsInChildren<Button>(true).Single(b =>
            b.GetComponentInChildren<Text>(true).text == (string)Call("HomesteadLocalization", "Text", key));
        bool Editing() => field.isFocused && EventSystem.current.currentSelectedGameObject == field.gameObject &&
            TextInput.IsVisible() && ZCursor.IsVisible && ZCursor.LockState == CursorLockMode.None;
        bool Released() => !panel.activeSelf && !TextInput.IsVisible() && !ZCursor.IsRequested;
        Check(panel.GetComponentsInChildren<Button>().Length == 2 && ButtonByKey("hs_common_save") && ButtonByKey("hs_blueprint_save_reset"),
            "Area Save panel has only Save and Reset");
        Check(Editing() && field.text.Length > 0 &&
              Math.Abs(field.selectionAnchorPosition - field.selectionFocusPosition) == field.text.Length,
            "Area Save focuses and selects the default name with cursor unlocked");
        field.text = "area_pick_probe";
        void SendFieldKey(KeyCode key, char character)
        {
            Event e = new() { type = EventType.KeyDown, keyCode = key, character = character };
            AccessTools.Method(typeof(Event), "QueueEvent").Invoke(null, new object[] { e });
            field.OnUpdateSelected(new BaseEventData(EventSystem.current));
        }
        SendFieldKey(KeyCode.Escape, '\0');
        Check(field.wasCanceled, "Unity canceled the focused field on Escape");
        Press(KeyCode.Escape);
        yield return null;
        Check(Released() && preview && Offset() == offset && Height() == height && preview.transform.rotation == rotation,
            "Area Save Escape restores preview controls with position offsets and rotation intact");
        Press(KeyCode.Mouse0);
        yield return null;
        yield return null;
        Check(Editing() && field.text == "area_pick_probe" && preview == GameObject.Find("HomesteadBlueprintHeldPreview"),
            "Area Save left-click restores focus and keeps the draft name and selection");
        EventSystem.current.SetSelectedGameObject(null);
        yield return null;
        Check(!field.isFocused && panel.activeSelf && ZCursor.IsVisible && TextInput.IsVisible(),
            "Area Save keeps cursor on blur without submitting");
        field.text = "";
        ButtonByKey("hs_common_save").onClick.Invoke();
        yield return null;
        Check(Editing() && preview, "Area Save keeps focus and selection after invalid name");
        field.text = "area_pick_probe";
        SendFieldKey(KeyCode.Return, '\r');
        yield return null;
        yield return null;
        string saved = Path.Combine(ProbePaths.Save, "Homestead", "Blueprints", "area_pick_probe.blueprint");
        Check(Released() && !preview && File.ReadLines(saved).Count(line => line.StartsWith("woodwall;")) == 1,
            "Area Save Enter saves the selected wall and releases the cursor");
        Pick();
        yield return null;
        Press(KeyCode.Mouse0);
        yield return null;
        ButtonByKey("hs_blueprint_save_reset").onClick.Invoke();
        Check(Released() && Offset() == Vector3.zero && Height() == 0f &&
              !(bool)type.GetProperty("HasSelection", Any).GetValue(null), "Area Save Reset clears the selection, offsets and cursor");
        Pick();
        yield return null;
        Press(KeyCode.Mouse0);
        yield return null;
        player.SetSelectedPiece(wall);
        yield return null;
        Check(Released(), "Area Save tool switch releases the cursor");
        ZDOMan.instance.DestroyZDO(wood);
    }
}
