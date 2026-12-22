using UnityEngine;

namespace Homestead;

internal static class ZonePlacementInput
{
    private const float InputEpsilon = 0.0001f;

    internal static bool IsBlueprintPreview => ZoneBlueprintPlacementTool.IsActive || ZoneBlueprintStorePreviewTool.IsActive;

    internal static bool RotationStepHeld => PlacementControlConfig.CanCycleRotation &&
        ConfigValueHelpers.IsWheelModifierHeld(PlacementControlConfig.RotationStepModifier);

    public static bool IsHammerPlacement(Player? player)
    {
        PieceTable? table = player != null ? player.GetBuildTool() : null;
        return table != null && ZoneBlueprintHammerTable.LooksLike(table);
    }

    public static bool IsPlaceActionDown()
    {
        return !Hud.InRadial() &&
               !ZInput.GetButton("JoyAltKeys") &&
               (ZInput.GetButtonDown("Attack") || ZInput.GetButtonDown("JoyPlace"));
    }

    public static bool ApplyYawScroll(ref float yaw)
    {
        float scroll = Input.GetAxis("Mouse ScrollWheel");
        if (Mathf.Abs(scroll) <= 0.001f)
        {
            return false;
        }

        ZoneAreaCameraZoomGuard.SuppressWheelZoomThisFrame();
        if (!ZInput.IsGamepadActive() && RotationStepHeld)
        {
            PlacementControlConfig.CycleRotationDivision(scroll);
            return false;
        }

        float deltaYaw = scroll > 0f ? PlacementControlConfig.RotationStep : -PlacementControlConfig.RotationStep;
        yaw = Mathf.Repeat(yaw + deltaYaw, 360f);
        return true;
    }

    public static bool ApplyOffset(ref Vector3 horizontalOffset, ref float heightOffset)
    {
        if (!PlacementControlConfig.PlacementAdjustEnabled)
        {
            return false;
        }

        int vertical = Input.GetKeyDown(KeyCode.PageUp) ? 1 : Input.GetKeyDown(KeyCode.PageDown) ? -1 : 0;
        Vector3 nudge = ZonePlacementOffset.GetArrowKeyLocalNudge();
        bool horizontal = nudge.sqrMagnitude > InputEpsilon;
        if (vertical == 0 && !horizontal) return false;

        bool large = PlacementControlConfig.LargeStepHeld;
        if (vertical != 0)
        {
            float step = large ? PlacementControlConfig.LargeStep : PlacementControlConfig.HeightStep;
            heightOffset = RoundOffset(heightOffset + vertical * step);
        }

        if (horizontal)
        {
            horizontalOffset += nudge * (large ? PlacementControlConfig.LargeStep : PlacementControlConfig.HorizontalStep);
        }

        return true;
    }

    public static float RoundOffset(float value)
    {
        return Mathf.Round(value * 1000f) / 1000f;
    }

    public static bool IsHoldingBuildTool(Player player)
    {
        ItemDrop.ItemData rightItem = ((Humanoid)player).GetRightItem();
        return rightItem?.m_shared?.m_buildPieces != null;
    }
}
