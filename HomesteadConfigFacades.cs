using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using JetBrains.Annotations;
using UnityEngine;

namespace Homestead;

internal static class GeneralConfig
{
    internal enum TabAccess
    {
        [ConfigChoice("Everyone")] Everyone,
        [ConfigChoice("Admins Only")] AdminsOnly
    }
    private static ConfigEntry<TabAccess> _tabAccess = null!;
    internal static bool CanUseTab => Player.m_localPlayer != null && HomesteadPlugin.ServerSettingsReady &&
        (_tabAccess.Value == TabAccess.Everyone || HomesteadPlugin.HasServerAdminStatus);
    private static ConfigEntry<HomesteadPlugin.Toggle> _serverConfigLocked = null!;

    public static void Bind(HomesteadPlugin plugin)
    {
        _serverConfigLocked = plugin.config(
            "01 - General",
            "Lock Configuration",
            HomesteadPlugin.Toggle.On,
            new ConfigDescription(
                "If on, the server controls synced settings.",
                null,
                new ConfigurationManagerAttributes { Order = 1000 }));
        _ = HomesteadPlugin.ConfigSync.AddLockingConfigEntry(_serverConfigLocked);
        _tabAccess = plugin.config("01 - General", "Homestead Tab Access", TabAccess.Everyone,
            "Who can see and select Homestead hammer tools. Existing chests and confirmation remain available. This is a UI restriction, not a server anti-cheat barrier.",
            order: 990);
    }
}

internal static class AreaRepairConfig
{
    private static ConfigEntry<float> _baseRadius = null!;
    private static ConfigEntry<float> _comfortRadiusScale = null!;

    public static float BaseRadius => Mathf.Clamp(_baseRadius.Value, 0f, 10f);
    public static float ComfortRadiusScale => Mathf.Clamp(_comfortRadiusScale.Value, 0f, 10f);
    public static bool Enabled => BaseRadius > 0f || ComfortRadiusScale > 0f;

    public static void Bind(HomesteadPlugin plugin)
    {
        _baseRadius = plugin.config(
            "01 - General",
            "Area Repair Base Radius",
            0f,
            new ConfigDescription(
                "Base radius in meters for Homestead area repair, including when Path of Valheiman is installed. This part does not require cozy comfort. Set both area repair radius values to 0 to disable area repair.",
                new AcceptableValueRange<float>(0f, 10f),
                new ConfigurationManagerAttributes { DisplaySection = "06 - Area Tools", Order = 890 }));
        _comfortRadiusScale = plugin.config(
            "01 - General",
            "Area Repair Comfort Radius Scale",
            4f,
            new ConfigDescription(
                "Extra area repair radius scale in meters multiplied by the cube root of your current comfort level while you are cozy. Set both area repair radius values to 0 to disable area repair.",
                new AcceptableValueRange<float>(0f, 10f),
                new ConfigurationManagerAttributes { DisplaySection = "06 - Area Tools", Order = 880 }));
    }
}

internal static class ClientConfig
{
    internal enum HammerMenuPlacement
    {
        [ConfigChoice("Dedicated Tab")] DedicatedTab,
        [ConfigChoice("Category Filter")] CategoryFilter
    }
    private static ConfigEntry<HammerMenuPlacement> _hammerMenuPlacement = null!;
    internal static bool UseHammerCategory => _hammerMenuPlacement.Value == HammerMenuPlacement.CategoryFilter;
    private static ConfigEntry<HomesteadPlugin.Toggle> _hudControlsHelp = null!;
    private static ConfigEntry<float> _statusHudX = null!;
    private static ConfigEntry<float> _statusHudY = null!;
    private static ConfigEntry<int> _statusHudFontSize = null!;

    public static Vector2 StatusHudPosition => new(Mathf.Clamp(_statusHudX.Value, 0f, 3000f), -Mathf.Clamp(_statusHudY.Value, 0f, 3000f));
    public static int StatusHudFontSize => Mathf.Clamp(_statusHudFontSize.Value, 10, 64);
    public static bool HudControlsHelpEnabled => _hudControlsHelp.Value == HomesteadPlugin.Toggle.On;

    public static void Bind(HomesteadPlugin plugin)
    {
        _hammerMenuPlacement = plugin.config(
            "02 - Client", "Hammer Menu Placement", HammerMenuPlacement.DedicatedTab,
            "Show Homestead tools and blueprints in a dedicated hammer tab or in Categories > Homestead. Choose CategoryFilter for SeneaL UI's building menu.",
            order: 1000,
            synchronizedSetting: false);
        _hudControlsHelp = plugin.config(
            "02 - Client",
            "HUD Controls Help",
            HomesteadPlugin.Toggle.On,
            "Show Build Camera conditions and available placement/grid shortcuts in the unified status HUD, independently of key hints. This single toggle controls the help lines; numeric status and area repair information remain visible. Client-only; changes apply immediately.",
            order: 990,
            synchronizedSetting: false);
        _statusHudX = plugin.config(
            "02 - Client",
            "Status HUD X Offset",
            30f,
            new ConfigDescription("Client-only X offset in pixels from the top-left corner for the unified status HUD.", new AcceptableValueRange<float>(0f, 3000f),
                new ConfigurationManagerAttributes { Order = 970 }),
            synchronizedSetting: false);
        _statusHudY = plugin.config(
            "02 - Client",
            "Status HUD Y Offset",
            150f,
            new ConfigDescription("Client-only Y offset in pixels from the top-left corner for the unified status HUD.", new AcceptableValueRange<float>(0f, 3000f),
                new ConfigurationManagerAttributes { Order = 960 }),
            synchronizedSetting: false);
        _statusHudFontSize = plugin.config(
            "02 - Client",
            "Status HUD Font Size",
            18,
            new ConfigDescription("Client-only font size for the unified status HUD. HUD width and height are calculated from this value.", new AcceptableValueRange<int>(10, 64),
                new ConfigurationManagerAttributes { Order = 980 }),
            synchronizedSetting: false);
    }
}

internal readonly struct BlueprintNetworkSettings
{
    public BlueprintNetworkSettings(int maxUploadBytes, int maxIconBytes)
    {
        MaxUploadBytes = maxUploadBytes;
        MaxIconBytes = maxIconBytes;
    }

    public int MaxUploadBytes { get; }
    public int MaxIconBytes { get; }
}

internal readonly struct BlueprintStoreSettings
{
    public BlueprintStoreSettings(
        int listingDays,
        int autoDelistMaxPurchases,
        int maxListingsPerSteamId)
    {
        ListingDays = listingDays;
        AutoDelistMaxPurchases = autoDelistMaxPurchases;
        MaxListingsPerSteamId = maxListingsPerSteamId;
    }

    public int ListingDays { get; }
    public int AutoDelistMaxPurchases { get; }
    public int MaxListingsPerSteamId { get; }
}

internal static class BlueprintConfig
{
    public const int BlueprintChestRows = 40;
    private const int FixedMaxIconKb = 500;
    private const float FixedStorePanelScale = 1.8f;

    private static ConfigEntry<BlueprintTerrainSupportMode> _terrainSupport = null!;
    private static ConfigEntry<KeyboardShortcut> _chestConfirmHotkey = null!;
    private static ConfigEntry<BlueprintAzuCraftyBoxesPullMode> _azuCraftyBoxesPullMode = null!;
    private static ConfigEntry<float> _terrainSupportContactTolerance = null!;
    private static ConfigEntry<float> _terrainSupportFeatherWidth = null!;
    private static ConfigEntry<int> _maxUploadKb = null!;
    private static ConfigEntry<int> _storeListingDays = null!;
    private static ConfigEntry<int> _storeAutoDelistMaxPurchases = null!;
    private static ConfigEntry<int> _storeMaxListingsPerSteamId = null!;
    private static ConfigEntry<int> _chestTimeoutMinutes = null!;
    private static ConfigEntry<int> _chestMapIconSize = null!;
    private static ConfigEntry<int> _maxActiveChestsPerPlayer = null!;
    private static ConfigEntry<float> _storeLargePanelX = null!;
    private static ConfigEntry<float> _storeLargePanelY = null!;
    private static ConfigEntry<float> _storeFormPanelX = null!;
    private static ConfigEntry<float> _storeFormPanelY = null!;
    private static ConfigEntry<BlueprintStoreNotificationMode> _storeNotificationMode = null!;
    private static ConfigEntry<float> _storeNotificationButtonX = null!;
    private static ConfigEntry<float> _storeNotificationButtonY = null!;
    private static ConfigEntry<KeyboardShortcut> _storeListModifierKey = null!;
    private static ConfigEntry<KeyboardShortcut> _storeBackHotkey = null!;
    private static ConfigEntry<float> _areaSaveMaxSide = null!;
    private static ConfigEntry<float> _areaSaveDefaultWidth = null!;
    private static ConfigEntry<float> _areaSaveDefaultDepth = null!;
    private static ConfigEntry<BlueprintAreaSaveCreatorMode> _areaSaveCreatorMode = null!;
    private static ConfigEntry<float> _areaDismantleMaxSide = null!;
    private static ConfigEntry<float> _areaDismantleDefaultWidth = null!;
    private static ConfigEntry<float> _areaDismantleDefaultDepth = null!;
    private static ConfigEntry<string> _areaDismantlePrefabBlacklist = null!;
    private static ConfigEntry<KeyboardShortcut> _areaToolUniformScaleModifierKey = null!;
    private static ConfigEntry<KeyboardShortcut> _areaToolDepthModifierKey = null!;
    private static ConfigEntry<KeyboardShortcut> _areaToolWidthModifierKey = null!;
    private static ConfigEntry<float> _previewGhostAlpha = null!;
    private static ConfigEntry<HomesteadPlugin.Toggle> _planPreviewMeshMerge = null!;
    private static readonly HashSet<string> BuiltInAreaDismantleProtectedPrefabs = new(StringComparer.OrdinalIgnoreCase)
    {
        ZoneBlueprintPlanChestPrefab.PrefabName,
        ZoneBlueprintStoreChestPrefab.PricePrefabName,
        ZoneBlueprintStoreChestPrefab.PurchasePrefabName,
        ZoneBlueprintStoreChestPrefab.PayoutPrefabName
    };

    public static KeyboardShortcut ChestConfirmHotkey => _chestConfirmHotkey.Value;
    public static bool AzuCraftyBoxesPullOnConfirm => _azuCraftyBoxesPullMode.Value != BlueprintAzuCraftyBoxesPullMode.Off;
    public static bool AzuCraftyBoxesPullOnOpen => _azuCraftyBoxesPullMode.Value == BlueprintAzuCraftyBoxesPullMode.OpenAndConfirm;
    public static float TerrainSupportContactTolerance => Mathf.Clamp(_terrainSupportContactTolerance.Value, 0.01f, 2f);
    public static float TerrainSupportFeatherWidth => Mathf.Clamp(_terrainSupportFeatherWidth.Value, 0f, 64f);
    public static int MaxUploadKb => Mathf.Clamp(_maxUploadKb.Value, 64, 16384);
    public static int MaxUploadBytes => MaxUploadKb * 1024;
    public static int MaxIconBytes => FixedMaxIconKb * 1024;
    public static BlueprintNetworkSettings NetworkSettings => new(MaxUploadBytes, MaxIconBytes);
    public static int StoreListingDays => Mathf.Clamp(_storeListingDays.Value, 0, 365);
    public static int StoreAutoDelistMaxPurchases => Mathf.Clamp(_storeAutoDelistMaxPurchases.Value, 0, 100000);
    public static int StoreMaxListingsPerSteamId => Mathf.Clamp(_storeMaxListingsPerSteamId.Value, 1, 200);
    public static BlueprintStoreSettings StoreSettings => new(StoreListingDays, StoreAutoDelistMaxPurchases, StoreMaxListingsPerSteamId);
    public static int ChestTimeoutMinutes => Mathf.Clamp(_chestTimeoutMinutes.Value, 0, 60);
    public static int ChestMapIconSize => Mathf.Clamp(_chestMapIconSize.Value, 0, 10);
    public static int MaxActiveChestsPerPlayer => Mathf.Clamp(_maxActiveChestsPerPlayer.Value, 0, 50);
    public static float StoreLargePanelScale => FixedStorePanelScale;
    public static Vector2 StoreLargePanelOffset => new(Mathf.Clamp(_storeLargePanelX.Value, -2000f, 2000f), Mathf.Clamp(_storeLargePanelY.Value, -2000f, 2000f));
    public static float StoreFormPanelScale => FixedStorePanelScale;
    public static Vector2 StoreFormPanelOffset => new(Mathf.Clamp(_storeFormPanelX.Value, -2000f, 2000f), Mathf.Clamp(_storeFormPanelY.Value, -2000f, 2000f));
    public static void SetStoreLargePanelOffset(Vector2 offset)
    {
        _storeLargePanelX.Value = Mathf.Clamp(offset.x, -2000f, 2000f);
        _storeLargePanelY.Value = Mathf.Clamp(offset.y, -2000f, 2000f);
    }

    public static void SetStoreFormPanelOffset(Vector2 offset)
    {
        _storeFormPanelX.Value = Mathf.Clamp(offset.x, -2000f, 2000f);
        _storeFormPanelY.Value = Mathf.Clamp(offset.y, -2000f, 2000f);
    }
    public static int StoreNotificationPollSeconds => StoreNotificationsEnabled ? 900 : 0;
    public static BlueprintStoreNotificationMode StoreNotificationMode => _storeNotificationMode.Value;
    public static bool StoreNotificationsEnabled => StoreNotificationMode != BlueprintStoreNotificationMode.Off;
    public static bool StoreNotificationAutoOpen => StoreNotificationMode == BlueprintStoreNotificationMode.AutoOpenPanel;
    public static bool StoreNotificationButtonEnabled => StoreNotificationsEnabled;
    public static Vector2 StoreNotificationButtonOffset => new(Mathf.Clamp(_storeNotificationButtonX.Value, -3000f, 3000f), Mathf.Clamp(_storeNotificationButtonY.Value, -3000f, 3000f));
    public static void SetStoreNotificationButtonOffset(Vector2 offset)
    {
        _storeNotificationButtonX.Value = Mathf.Clamp(offset.x, -3000f, 3000f);
        _storeNotificationButtonY.Value = Mathf.Clamp(offset.y, -3000f, 3000f);
    }

    public static KeyboardShortcut StoreListModifierKey => _storeListModifierKey.Value;
    public static string StoreListModifierLabel => ConfigValueHelpers.FormatShortcut(StoreListModifierKey);
    public static bool IsStoreListModifierHeld() => ConfigValueHelpers.IsShortcutHeld(StoreListModifierKey, allowUnbound: true);
    public static KeyboardShortcut StoreBackHotkey => _storeBackHotkey.Value;
    public static string StoreBackHotkeyLabel => ConfigValueHelpers.FormatShortcut(StoreBackHotkey);
    public static bool IsStoreBackHotkeyDown() => ConfigValueHelpers.IsShortcutDown(StoreBackHotkey);
    public static float AreaSaveMaxSide => Mathf.Clamp(_areaSaveMaxSide.Value, 2f, 256f);
    public static float AreaSaveDefaultWidth => Mathf.Clamp(_areaSaveDefaultWidth.Value, 2f, AreaSaveMaxSide);
    public static float AreaSaveDefaultDepth => Mathf.Clamp(_areaSaveDefaultDepth.Value, 2f, AreaSaveMaxSide);
    public static BlueprintAreaSaveCreatorMode AreaSaveCreatorMode => _areaSaveCreatorMode.Value;
    public static bool AreaSaveAllowsCreator(long playerId, long creator)
    {
        if (creator == playerId)
        {
            return true;
        }

        return AreaSaveCreatorMode switch
        {
            BlueprintAreaSaveCreatorMode.AllCreators => true,
            BlueprintAreaSaveCreatorMode.OwnedAndCreatorless => creator == 0L,
            _ => false
        };
    }

    public static string AreaSaveEligibleTargetLabel => AreaSaveCreatorMode switch
    {
        BlueprintAreaSaveCreatorMode.AllCreators => "WearNTear",
        BlueprintAreaSaveCreatorMode.OwnedAndCreatorless => "own, clan-owned or creatorless WearNTear",
        _ => "own or clan-owned WearNTear"
    };
    public static Color AreaSaveBoundaryColor => new(1f, 0.9f, 0.2f, 0.9f);
    public static float AreaDismantleMaxSide => Mathf.Clamp(_areaDismantleMaxSide.Value, 1f, 128f);
    public static float AreaDismantleDefaultWidth => Mathf.Clamp(_areaDismantleDefaultWidth.Value, 1f, AreaDismantleMaxSide);
    public static float AreaDismantleDefaultDepth => Mathf.Clamp(_areaDismantleDefaultDepth.Value, 1f, AreaDismantleMaxSide);
    public static Color AreaDismantleBoundaryColor => new(1f, 0.3f, 0.12f, 0.9f);
    public static HashSet<string> AreaDismantlePrefabBlacklist => ConfigValueHelpers.SplitPrefabList(_areaDismantlePrefabBlacklist.Value);
    public static KeyboardShortcut AreaToolUniformScaleModifierKey => _areaToolUniformScaleModifierKey.Value;
    public static string AreaToolUniformScaleModifierLabel => ConfigValueHelpers.FormatShortcut(AreaToolUniformScaleModifierKey);
    public static string AreaToolUniformScaleInputLabel => AreaToolUniformScaleModifierKey.MainKey == KeyCode.None ? "" : $"{AreaToolUniformScaleModifierLabel}+Wheel";
    public static KeyboardShortcut AreaToolDepthModifierKey => _areaToolDepthModifierKey.Value;
    public static string AreaToolDepthModifierLabel => ConfigValueHelpers.FormatShortcut(AreaToolDepthModifierKey);
    public static string AreaToolDepthInputLabel => AreaToolDepthModifierKey.MainKey == KeyCode.None ? "" : $"{AreaToolDepthModifierLabel}+Wheel";
    public static KeyboardShortcut AreaToolWidthModifierKey => _areaToolWidthModifierKey.Value;
    public static string AreaToolWidthModifierLabel => ConfigValueHelpers.FormatShortcut(AreaToolWidthModifierKey);
    public static string AreaToolWidthInputLabel => AreaToolWidthModifierKey.MainKey == KeyCode.None ? "" : $"{AreaToolWidthModifierLabel}+Wheel";
    public static bool IsAreaToolUniformScaleModifierHeld() => AreaToolUniformScaleModifierKey.MainKey != KeyCode.None && ConfigValueHelpers.IsShortcutHeld(AreaToolUniformScaleModifierKey, allowUnbound: false);
    public static bool IsAreaToolDepthModifierHeld() => ConfigValueHelpers.IsShortcutHeld(AreaToolDepthModifierKey, allowUnbound: false);
    public static bool IsAreaToolWidthModifierHeld() => ConfigValueHelpers.IsShortcutHeld(AreaToolWidthModifierKey, allowUnbound: false);

    public static bool ShouldApplyTerrainSupport(Player player)
    {
        return _terrainSupport.Value switch
        {
            BlueprintTerrainSupportMode.On => true,
            BlueprintTerrainSupportMode.AdminDebug => IsAdminDebugPlayer(player),
            _ => false
        };
    }

    public static Color PreviewGhostColor => new(1f, 1f, 1f, _previewGhostAlpha.Value);
    public static bool PlanPreviewMeshMerge => _planPreviewMeshMerge.Value == HomesteadPlugin.Toggle.On;
    internal static event EventHandler PlanPreviewMeshMergeChanged
    {
        add => _planPreviewMeshMerge.SettingChanged += value;
        remove => _planPreviewMeshMerge.SettingChanged -= value;
    }

    public static void Bind(HomesteadPlugin plugin)
    {
        _areaSaveMaxSide = plugin.config(
            "06 - Area Tools",
            "Area Save Max Side Length",
            64f,
            new ConfigDescription("Server-synced maximum side length in meters for the hammer Area Save blueprint rectangle.", new AcceptableValueRange<float>(2f, 256f),
                new ConfigurationManagerAttributes { Order = 990 }));
        _planPreviewMeshMerge = plugin.config(
            "07 - Blueprint",
            "Plan Preview Mesh Merge",
            HomesteadPlugin.Toggle.On,
            new ConfigDescription(
                "Combine eligible pieces in held blueprint, construction chest and Blueprint Store previews. Held blueprints and funded construction pieces keep their original materials. Store previews use full opacity. Switch Off to draw pieces individually.",
                null,
                new ConfigurationManagerAttributes { Order = 1010 }),
            synchronizedSetting: false);
        _previewGhostAlpha = plugin.config(
            "07 - Blueprint",
            "Preview Ghost Alpha",
            0.8f,
            new ConfigDescription(
                "Opacity of pieces with missing materials in a placed blueprint chest. 0 hides them and 1 shows them at full opacity.",
                new AcceptableValueRange<float>(0f, 1f),
                new ConfigurationManagerAttributes { Order = 1005 }),
            synchronizedSetting: false);
        _terrainSupport = plugin.config(
            "07 - Blueprint",
            "Terrain Support",
            BlueprintTerrainSupportMode.Off,
            new ConfigDescription(
                "Controls native blueprint terrain support. Off only places WearNTear. On restores saved support contacts for future blueprint confirmations and replaces overlapping height edits within the support/feather footprint. Completed blueprints are not changed retroactively. AdminDebug uses the same terrain behavior only when the placing player is admin and has debug/no-cost build enabled.",
                null,
                new ConfigurationManagerAttributes { Order = 930 }));
        _chestConfirmHotkey = plugin.config(
            "07 - Blueprint",
            "Blueprint Chest Confirm Hotkey",
            new KeyboardShortcut(KeyCode.E, KeyCode.LeftAlt),
            new ConfigDescription(
                "Client-only hotkey for confirming a Homestead blueprint chest. The default is Alt+E.",
                null,
                new ConfigurationManagerAttributes { Order = 1000 }),
            synchronizedSetting: false);
        _azuCraftyBoxesPullMode = plugin.config(
            "07 - Blueprint",
            "AzuCraftyBoxes Pull Mode",
            BlueprintAzuCraftyBoxesPullMode.ConfirmOnly,
            new ConfigDescription(
                "Pulls missing blueprint materials from allowed nearby containers using CraftFrom when installed, otherwise AzuCraftyBoxes. ConfirmOnly pulls when confirming the blueprint. OpenAndConfirm also pulls before opening the blueprint chest. The existing setting name is retained to preserve saved preferences.",
                null,
                new ConfigurationManagerAttributes { Order = 940 }));
        _terrainSupportContactTolerance = plugin.config(
            "07 - Blueprint",
            "Blueprint Terrain Support Contact Tolerance",
            0.5f,
            new ConfigDescription(
                "How close terrain must be to the lowest WearNTear bottom at a 1m x/z cell to be saved as a blueprint terrain support contact.",
                new AcceptableValueRange<float>(0.01f, 2f),
                new ConfigurationManagerAttributes { Order = 920 }));
        _terrainSupportFeatherWidth = plugin.config(
            "07 - Blueprint",
            "Blueprint Terrain Support Feather Width",
            4f,
            new ConfigDescription(
                "Meters around blueprint terrain support contact footprints that blend back to native terrain. Set to 0 to only change exact contact cells.",
                new AcceptableValueRange<float>(0f, 64f),
                new ConfigurationManagerAttributes { Order = 910 }));
        _maxUploadKb = plugin.config(
            "07 - Blueprint",
            "Max Blueprint Upload KB",
            2048,
            new ConfigDescription(
                "Server-synced maximum uncompressed blueprint text size for a client blueprint upload. This is checked before blueprint parsing.",
                new AcceptableValueRange<int>(64, 16384),
                new ConfigurationManagerAttributes { Order = 950 }));
        _storeListingDays = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Listing Days",
            0,
            new ConfigDescription(
                "How many days a blueprint store listing stays visible from the time it is listed before the server can automatically hide it. Set to 0 to disable automatic delisting.",
                new AcceptableValueRange<int>(0, 365),
                new ConfigurationManagerAttributes { Order = 990 }));
        _storeAutoDelistMaxPurchases = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Auto Delist Max Purchases",
            0,
            new ConfigDescription(
                "Only listings with this many purchases or fewer are automatically hidden after Blueprint Store Listing Days. Default 0 means only listings with no purchases are auto-delisted.",
                new AcceptableValueRange<int>(0, 100000),
                new ConfigurationManagerAttributes { Order = 980 }));
        _storeMaxListingsPerSteamId = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Max Listings Per SteamID",
            10,
            new ConfigDescription(
                "Server-synced maximum active blueprint store listings allowed for one SteamID/platform identity.",
                new AcceptableValueRange<int>(1, 200),
                new ConfigurationManagerAttributes { Order = 1000 }));
        _chestTimeoutMinutes = plugin.config(
            "07 - Blueprint",
            "Blueprint Chest Timeout Minutes",
            30,
            new ConfigDescription(
                "Minutes since last interaction before empty Homestead blueprint/build/store chests are removed. Set to 0 to disable automatic chest cleanup. A chest is kept while it has visible items, absorbed materials, price items, purchase deposits, or payout contents.",
                new AcceptableValueRange<int>(0, 60),
                new ConfigurationManagerAttributes { Order = 960 }));
        _chestMapIconSize = plugin.config(
            "07 - Blueprint",
            "Blueprint Chest Map Icon Size",
            1,
            new ConfigDescription(
                "Client-only icon size for your Homestead blueprint/build/store chests on the large map. Set to 0 to hide these map icons.",
                new AcceptableValueRange<int>(0, 10),
                new ConfigurationManagerAttributes { Order = 990 }),
            synchronizedSetting: false);
        _maxActiveChestsPerPlayer = plugin.config(
            "07 - Blueprint",
            "Max Active Blueprint Chests Per SteamID",
            5,
            new ConfigDescription(
                "Maximum active Homestead blueprint/build/store chests per Steam/platform identity. Set to 0 to disable this limit. If a platform identity cannot be resolved, Homestead falls back to the Valheim playerID.",
                new AcceptableValueRange<int>(0, 50),
                new ConfigurationManagerAttributes { Order = 970 }));
        _storeLargePanelX = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Large Panel X Offset",
            0f,
            new ConfigDescription(
                "Hidden client-only X offset from screen center for the Blueprint Store listing and offers panels. Use the in-game panel drag instead of editing this manually.",
                new AcceptableValueRange<float>(-2000f, 2000f),
                new ConfigurationManagerAttributes { Browsable = false }),
            synchronizedSetting: false);
        _storeLargePanelY = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Large Panel Y Offset",
            0f,
            new ConfigDescription(
                "Hidden client-only Y offset from screen center for the Blueprint Store listing and offers panels. Use the in-game panel drag instead of editing this manually.",
                new AcceptableValueRange<float>(-2000f, 2000f),
                new ConfigurationManagerAttributes { Browsable = false }),
            synchronizedSetting: false);
        _storeFormPanelX = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Form Panel X Offset",
            0f,
            new ConfigDescription(
                "Hidden client-only X offset from screen center for Blueprint Store form panels. Use the in-game panel drag instead of editing this manually.",
                new AcceptableValueRange<float>(-2000f, 2000f),
                new ConfigurationManagerAttributes { Browsable = false }),
            synchronizedSetting: false);
        _storeFormPanelY = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Form Panel Y Offset",
            0f,
            new ConfigDescription(
                "Hidden client-only Y offset from screen center for Blueprint Store form panels. Use the in-game panel drag instead of editing this manually.",
                new AcceptableValueRange<float>(-2000f, 2000f),
                new ConfigurationManagerAttributes { Browsable = false }),
            synchronizedSetting: false);
        _storeNotificationMode = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Notification Mode",
            BlueprintStoreNotificationMode.BadgeOnly,
            new ConfigDescription(
                "Client-only display mode for Blueprint Store notifications. Off hides the notification button and disables fallback polling. BadgeOnly keeps the button and unread count visible without opening the panel automatically. AutoOpenPanel opens the notification panel when a new unread notification arrives.",
                null,
                new ConfigurationManagerAttributes { Order = 950 }),
            synchronizedSetting: false);
        _storeNotificationButtonX = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Notification Button X Offset",
            -333f,
            new ConfigDescription(
                "Hidden client-only default/current X offset for the floating Blueprint Store notification button from the top-right screen anchor. Dragging the in-game button also updates this value.",
                new AcceptableValueRange<float>(-3000f, 3000f),
                new ConfigurationManagerAttributes { Browsable = false }),
            synchronizedSetting: false);
        _storeNotificationButtonY = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Notification Button Y Offset",
            -55f,
            new ConfigDescription(
                "Hidden client-only default/current Y offset for the floating Blueprint Store notification button from the top-right screen anchor. Dragging the in-game button also updates this value.",
                new AcceptableValueRange<float>(-3000f, 3000f),
                new ConfigurationManagerAttributes { Browsable = false }),
            synchronizedSetting: false);
        _storeListModifierKey = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store List Modifier Key",
            new KeyboardShortcut(KeyCode.LeftAlt),
            new ConfigDescription(
                "Client-only modifier key held while left-clicking a blueprint in the Homestead build tab to place its Blueprint Store price chest. Set to None to use left-click without a modifier.",
                null,
                new ConfigurationManagerAttributes { Order = 940 }),
            synchronizedSetting: false);
        _storeBackHotkey = plugin.config(
            "08 - Blueprint Store",
            "Blueprint Store Back Hotkey",
            new KeyboardShortcut(KeyCode.Mouse3),
            new ConfigDescription(
                "Client-only hotkey for returning from Blueprint Store sub-panels such as the offers view. Player-facing labels use one-based mouse button names, so Unity Mouse0 is shown as Mouse1.",
                null,
                new ConfigurationManagerAttributes { Order = 930 }),
            synchronizedSetting: false);
        _areaSaveDefaultWidth = plugin.config(
            "06 - Area Tools",
            "Area Save Default Width",
            8f,
            new ConfigDescription("Client-only default Area Save rectangle width. This is clamped by the server max side length.", new AcceptableValueRange<float>(2f, 256f),
                new ConfigurationManagerAttributes { Order = 980 }),
            synchronizedSetting: false);
        _areaSaveDefaultDepth = plugin.config(
            "06 - Area Tools",
            "Area Save Default Depth",
            8f,
            new ConfigDescription("Client-only default Area Save rectangle depth. Set a different value from width to start as a rectangle.", new AcceptableValueRange<float>(2f, 256f),
                new ConfigurationManagerAttributes { Order = 970 }),
            synchronizedSetting: false);
        _areaSaveCreatorMode = plugin.config(
            "06 - Area Tools",
            "Area Save Creator Mode",
            BlueprintAreaSaveCreatorMode.AllCreators,
            "Controls which WearNTear objects Area Save can select and save. AllCreators allows every creator. OwnedOnly allows your own pieces and, with Clan on client and server, pieces by current members of your primary clan (Leader/Officer/Member, including offline creators; Guest links excluded). OwnedAndCreatorless also allows creator=0. Clan membership is checked again when saving; if unavailable, only the extra clan allowance is disabled. Does not affect Area Dismantle or change piece creators.",
            order: 1000);
        _areaDismantleMaxSide = plugin.config(
            "06 - Area Tools",
            "Area Dismantle Max Side Length",
            8f,
            new ConfigDescription("Server-synced maximum side length in meters for the hammer Area Dismantle rectangle.", new AcceptableValueRange<float>(1f, 128f),
                new ConfigurationManagerAttributes { Order = 950 }));
        _areaDismantleDefaultWidth = plugin.config(
            "06 - Area Tools",
            "Area Dismantle Default Width",
            4f,
            new ConfigDescription("Client-only default Area Dismantle rectangle width. This is clamped by the server max side length.", new AcceptableValueRange<float>(1f, 128f),
                new ConfigurationManagerAttributes { Order = 940 }),
            synchronizedSetting: false);
        _areaDismantleDefaultDepth = plugin.config(
            "06 - Area Tools",
            "Area Dismantle Default Depth",
            4f,
            new ConfigDescription("Client-only default Area Dismantle rectangle depth. Set a different value from width to start as a rectangle.", new AcceptableValueRange<float>(1f, 128f),
                new ConfigurationManagerAttributes { Order = 930 }),
            synchronizedSetting: false);
        _areaDismantlePrefabBlacklist = plugin.config(
            "06 - Area Tools",
            "Area Dismantle Prefab Blacklist",
            "piece_stuward",
            "Comma-separated additional prefab names that Area Dismantle will never dismantle. Homestead blueprint/store chests are always protected internally.",
            order: 960);
        PruneBuiltInAreaDismantleBlacklistEntries();
        _areaToolUniformScaleModifierKey = plugin.config(
            "06 - Area Tools",
            "Area Tool Uniform Scale Modifier Key",
            new KeyboardShortcut(KeyCode.LeftAlt),
            "Client-only modifier key held while using the mouse wheel to resize both the width and depth of Area Save and Area Dismantle rectangles. Set to None to disable uniform wheel resizing.",
            order: 920,
            synchronizedSetting: false);
        _areaToolDepthModifierKey = plugin.config(
            "06 - Area Tools",
            "Area Tool Depth Modifier Key",
            new KeyboardShortcut(KeyCode.Mouse3),
            "Client-only modifier key held while using the mouse wheel to resize only the depth of Area Save and Area Dismantle rectangles. Set to None to disable depth-only wheel resizing.",
            order: 900,
            synchronizedSetting: false);
        _areaToolWidthModifierKey = plugin.config(
            "06 - Area Tools",
            "Area Tool Width Modifier Key",
            new KeyboardShortcut(KeyCode.Mouse4),
            "Client-only modifier key held while using the mouse wheel to resize only the width of Area Save and Area Dismantle rectangles. Set to None to disable width-only wheel resizing.",
            order: 910,
            synchronizedSetting: false);
    }

    private static bool IsAdminDebugPlayer(Player player)
    {
        return player != null && player.NoCostCheat() && IsAdminPlayer(player);
    }

    private static bool IsAdminPlayer(Player player)
    {
        if (ZNet.instance == null || player == null)
        {
            return false;
        }

        if (player == Player.m_localPlayer)
        {
            return HomesteadPlugin.HasServerAdminStatus;
        }

        if (!ZNet.instance.IsServer() || ZDOMan.instance == null)
        {
            return false;
        }

        long playerId = player.GetPlayerID();
        if (playerId == 0L)
        {
            return false;
        }

        foreach (ZNetPeer peer in ZNet.instance.m_peers)
        {
            if (peer == null || !peer.IsReady() || peer.m_characterID.IsNone())
            {
                continue;
            }

            ZDO character = ZDOMan.instance.GetZDO(peer.m_characterID);
            if (character == null || character.GetLong(ZDOVars.s_playerID, 0L) != playerId)
            {
                continue;
            }

            string hostName = peer.m_rpc?.m_socket?.GetHostName() ?? "";
            return hostName.Length > 0 && ZNet.instance.IsAdmin(hostName);
        }

        return false;
    }

    private static void PruneBuiltInAreaDismantleBlacklistEntries()
    {
        List<string> entries = (_areaDismantlePrefabBlacklist.Value ?? "")
            .Split([','], StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Trim())
            .Where(entry => !string.IsNullOrWhiteSpace(entry))
            .ToList();
        List<string> filtered = entries
            .Where(entry => !BuiltInAreaDismantleProtectedPrefabs.Contains(entry))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (filtered.Count != entries.Count ||
            !filtered.SequenceEqual(entries, StringComparer.OrdinalIgnoreCase))
        {
            _areaDismantlePrefabBlacklist.Value = string.Join(",", filtered);
        }
    }

}

internal static class BuildCameraConfig
{
    private static ConfigEntry<HomesteadPlugin.Toggle> _enabled = null!;
    private static ConfigEntry<string> _toolBlacklist = null!;
    private static string? _cachedToolBlacklist;
    private static HashSet<string> _blockedTools = new(StringComparer.OrdinalIgnoreCase);
    private static ConfigEntry<HomesteadPlugin.Toggle> _requireCraftingStation = null!;
    private static ConfigEntry<float> _resourcePickupRange = null!;
    private static ConfigEntry<float> _resourcePickupRangePerComfortLevel = null!;
    private static ConfigEntry<float> _maxPlaceDistance = null!;
    private static ConfigEntry<float> _maxPlaceDistancePerComfortLevel = null!;
    private static ConfigEntry<float> _baseDistanceFromAvatar = null!;
    private static ConfigEntry<float> _distancePerComfortLevel = null!;
    private static ConfigEntry<float> _moveSpeedMultiplier = null!;
    private static ConfigEntry<KeyboardShortcut> _toggleHotkey = null!;
    private static ConfigEntry<KeyboardShortcut> _lookAtLockHotkey = null!;
    private static ConfigEntry<int> _minimumComfortLevel = null!;
    private static ConfigEntry<float> _helmetLightOffsetForward = null!;
    private static ConfigEntry<float> _helmetLightOffsetUp = null!;

    public static bool Enabled => _enabled.Value.IsOn();
    public static bool RequireCraftingStation => _requireCraftingStation.Value.IsOn();
    public static float ResourcePickupRange => Mathf.Clamp(_resourcePickupRange.Value, 0f, 100f);
    public static float ResourcePickupRangePerComfortLevel => Mathf.Clamp(_resourcePickupRangePerComfortLevel.Value, 0f, 10f);
    public static float MaxPlaceDistance => Mathf.Clamp(_maxPlaceDistance.Value, 5f, 100f);
    public static float MaxPlaceDistancePerComfortLevel => Mathf.Clamp(_maxPlaceDistancePerComfortLevel.Value, 0f, 10f);
    public static float BaseDistanceFromAvatar => Mathf.Clamp(_baseDistanceFromAvatar.Value, 1f, 500f);
    public static float DistancePerComfortLevel => Mathf.Clamp(_distancePerComfortLevel.Value, 0f, 50f);
    public static float MoveSpeedMultiplier => Mathf.Clamp(_moveSpeedMultiplier.Value, 0.1f, 20f);
    public static KeyboardShortcut ToggleHotkey => _toggleHotkey.Value;
    public static KeyboardShortcut LookAtLockHotkey => _lookAtLockHotkey.Value;
    public static int MinimumComfortLevel => Mathf.Clamp(_minimumComfortLevel.Value, 0, 30);
    public static float HelmetLightOffsetForward => Mathf.Clamp(_helmetLightOffsetForward.Value, -5f, 5f);
    public static float HelmetLightOffsetUp => Mathf.Clamp(_helmetLightOffsetUp.Value, -5f, 5f);

    public static bool IsToolBlocked(string prefabName)
    {
        string value = _toolBlacklist.Value;
        // Read the current value so local edits, reloads and ServerSync all
        // invalidate the parsed list without event subscriptions or per-frame splits.
        if (!string.Equals(value, _cachedToolBlacklist, StringComparison.Ordinal))
        {
            _blockedTools = ConfigValueHelpers.SplitPrefabList(value);
            _cachedToolBlacklist = value;
        }
        return _blockedTools.Contains(prefabName);
    }

    public static void Bind(HomesteadPlugin plugin)
    {
        _enabled = plugin.config(
            "05 - Build Camera",
            "Enabled",
            HomesteadPlugin.Toggle.On,
            new ConfigDescription(
                "Enables Homestead's free build camera. Disable this if using the standalone BuildCameraCHE camera. When Path of Valheiman compatibility is active, turning this off also keeps its camera inactive.",
                null,
                new ConfigurationManagerAttributes { Order = 1000 }));
        _toolBlacklist = plugin.config(
            "05 - Build Camera",
            "Build Camera Tool Blacklist",
            "Hoe, Cultivator",
            new ConfigDescription(
                "Comma-separated item prefab names that cannot use the build camera. Exact names are matched without case sensitivity; surrounding spaces are ignored. Other tools with a build menu, including mod-added hammers, remain allowed. Leave empty to exclude none. Changes apply while playing; equipping a blocked tool exits the camera and hides only its help, leaving Grid Snap available.",
                null,
                new ConfigurationManagerAttributes { Order = 997 }));
        _requireCraftingStation = plugin.config(
            "05 - Build Camera",
            "Require Crafting Station",
            HomesteadPlugin.Toggle.On,
            new ConfigDescription(
                "If on, entering build camera mode requires a nearby crafting station, such as a workbench. Turning this off leaves the comfort restriction and ordinary piece crafting-station requirements unchanged.",
                null,
                new ConfigurationManagerAttributes { Order = 995 }));
        _minimumComfortLevel = plugin.config(
            "05 - Build Camera",
            "Restriction Mode Minimum Comfort Level",
            1,
            new ConfigDescription(
                "Minimum comfort level required to enter and stay in build camera mode. Set to 0 to disable the comfort restriction.",
                new AcceptableValueRange<int>(0, 30),
                new ConfigurationManagerAttributes { Order = 990 }));
        _baseDistanceFromAvatar = plugin.config(
            "05 - Build Camera",
            "Base Camera Distance From Avatar",
            32f,
            new ConfigDescription(
                "Base distance in meters that the build camera can move away from your player avatar before comfort scaling is added.",
                new AcceptableValueRange<float>(1f, 500f),
                new ConfigurationManagerAttributes { Order = 980 }));
        _distancePerComfortLevel = plugin.config(
            "05 - Build Camera",
            "Camera Distance Per Comfort Level",
            3f,
            new ConfigDescription(
                "Extra build camera distance in meters added for each current comfort level. Set to 0 to use a fixed camera distance.",
                new AcceptableValueRange<float>(0f, 50f),
                new ConfigurationManagerAttributes { Order = 970 }));
        _maxPlaceDistance = plugin.config(
            "05 - Build Camera",
            "Max Place Distance",
            5f,
            new ConfigDescription(
                "Base Player.m_maxPlaceDistance in meters while build camera mode is active. Valheim default is 5.",
                new AcceptableValueRange<float>(5f, 100f),
                new ConfigurationManagerAttributes { Order = 960 }));
        _maxPlaceDistancePerComfortLevel = plugin.config(
            "05 - Build Camera",
            "Max Place Distance Per Comfort Level",
            2f,
            new ConfigDescription(
                "Extra Player.m_maxPlaceDistance in meters added for each current comfort level while build camera mode is active.",
                new AcceptableValueRange<float>(0f, 10f),
                new ConfigurationManagerAttributes { Order = 950 }));
        _resourcePickupRange = plugin.config(
            "05 - Build Camera",
            "Resource Pickup Range",
            2f,
            new ConfigDescription(
                "Base distance in meters from which build camera mode can pick up resources on the ground. Valheim default is 2.",
                new AcceptableValueRange<float>(0f, 100f),
                new ConfigurationManagerAttributes { Order = 940 }));
        _resourcePickupRangePerComfortLevel = plugin.config(
            "05 - Build Camera",
            "Resource Pickup Range Per Comfort Level",
            0.5f,
            new ConfigDescription(
                "Extra build camera resource pickup range in meters added for each current comfort level.",
                new AcceptableValueRange<float>(0f, 10f),
                new ConfigurationManagerAttributes { Order = 930 }));
        _moveSpeedMultiplier = plugin.config(
            "05 - Build Camera",
            "Camera Move Speed Multiplier",
            3f,
            new ConfigDescription(
                "Multiplies build camera panning speed.",
                new AcceptableValueRange<float>(0.1f, 20f),
                new ConfigurationManagerAttributes { Order = 965 }));
        _toggleHotkey = plugin.config(
            "05 - Build Camera",
            "Toggle Build Camera Hotkey",
            new KeyboardShortcut(KeyCode.B),
            new ConfigDescription(
                "Client-only hotkey that toggles build camera mode while a build tool is equipped.",
                null,
                new ConfigurationManagerAttributes { Order = 910 }),
            synchronizedSetting: false);
        _lookAtLockHotkey = plugin.config(
            "05 - Build Camera",
            "Look At Lock Hotkey",
            new KeyboardShortcut(KeyCode.N),
            new ConfigDescription(
                "Client-only hotkey that toggles build camera look-at lock while build camera mode is active.",
                null,
                new ConfigurationManagerAttributes { Order = 900 }),
            synchronizedSetting: false);

        _helmetLightOffsetForward = plugin.config(
            "02 - Client",
            "Dvergr Circlet Light Forward Offset",
            0.65f,
            new ConfigDescription("Client-only Dvergr circlet light offset along the build camera forward axis.", new AcceptableValueRange<float>(-5f, 5f),
                new ConfigurationManagerAttributes { DisplaySection = "05 - Build Camera", Order = 890 }),
            synchronizedSetting: false);
        _helmetLightOffsetUp = plugin.config(
            "02 - Client",
            "Dvergr Circlet Light Up Offset",
            -0.08f,
            new ConfigDescription("Client-only Dvergr circlet light offset along the build camera up axis.", new AcceptableValueRange<float>(-5f, 5f),
                new ConfigurationManagerAttributes { DisplaySection = "05 - Build Camera", Order = 880 }),
            synchronizedSetting: false);
    }
}

internal static class PlacementControlConfig
{
    internal enum PositionControlPriority
    {
        [ConfigChoice("Infinity Hammer")] InfinityHammer,
        [ConfigChoice("Homestead")] Homestead
    }
    private static ConfigEntry<KeyboardShortcut> _gridSnapToggleHotkey = null!;
    private static ConfigEntry<float> _gridSnapSize = null!;
    private static ConfigEntry<float> _cultivatorGridSize = null!;
    private static ConfigEntry<HomesteadPlugin.Toggle> _placementAdjustEnabled = null!;
    private static ConfigEntry<PositionControlPriority> _positionControlPriority = null!;
    private static ConfigEntry<float> _placementAdjustHeightStep = null!;
    private static ConfigEntry<float> _placementAdjustHorizontalStep = null!;
    private static ConfigEntry<float> _largeStep = null!;
    private static ConfigEntry<KeyboardShortcut> _largeStepModifier = null!;
    private static ConfigEntry<string> _rotationDivisions = null!;
    private static ConfigEntry<KeyboardShortcut> _rotationStepModifier = null!;
    private static int[] _divisions = [16];
    private static int _divisionIndex;
    private static int _initialDivisionIndex;
    private static ConfigEntry<KeyboardShortcut> _xRotationModifier = null!;
    private static ConfigEntry<KeyboardShortcut> _zRotationModifier = null!;
    private static ConfigEntry<KeyboardShortcut> _copyRotationHotkey = null!;
    private static ConfigEntry<KeyboardShortcut> _resetRotationHotkey = null!;

    // Normalize on assignment so the slider, saved value and placement all use the same spacing.
    private sealed class GridSizeRange(float min, float max, float stepsPerMeter) : AcceptableValueRange<float>(min, max)
    {
        public override object Clamp(object value) => Mathf.Round((float)base.Clamp(value) * stepsPerMeter) / stepsPerMeter;
        public override bool IsValid(object value) => value is float size && size == (float)Clamp(size);
    }

    public static KeyboardShortcut GridSnapToggleHotkey => _gridSnapToggleHotkey.Value;
    public static float HammerGridSize => _gridSnapSize.Value;
    public static float CultivatorGridSize => _cultivatorGridSize.Value;
    public static bool PlacementAdjustEnabled => _placementAdjustEnabled.Value.IsOn();
    public static bool PreferHomesteadPosition => _positionControlPriority.Value == PositionControlPriority.Homestead;
    public static float HeightStep => Mathf.Clamp(_placementAdjustHeightStep.Value, 0.01f, 10f);
    public static float HorizontalStep => Mathf.Clamp(_placementAdjustHorizontalStep.Value, 0.01f, 10f);
    public static float LargeStep => _largeStep.Value;
    public static KeyboardShortcut LargeStepModifier => _largeStepModifier.Value;
    public static bool LargeStepHeld => ConfigValueHelpers.IsShortcutHeld(LargeStepModifier, allowUnbound: false);
    public static int RotationDivision => _divisions[_divisionIndex];
    public static float RotationStep => 360f / RotationDivision;
    public static KeyboardShortcut RotationStepModifier => _rotationStepModifier.Value;
    public static bool CanCycleRotation => _divisions.Length > 1 && RotationStepModifier.MainKey != KeyCode.None;
    public static KeyboardShortcut XRotationModifier => _xRotationModifier.Value;
    public static KeyboardShortcut ZRotationModifier => _zRotationModifier.Value;
    public static KeyboardShortcut CopyRotationHotkey => _copyRotationHotkey.Value;
    public static KeyboardShortcut ResetRotationHotkey => _resetRotationHotkey.Value;

    public static void Bind(HomesteadPlugin plugin)
    {
        _gridSnapToggleHotkey = plugin.config(
            "04 - Placement Controls",
            "Grid Snap Toggle Hotkey",
            new KeyboardShortcut(KeyCode.F3),
            new ConfigDescription("Client-only hotkey that toggles grid snapping on or off while placing build pieces or Homestead blueprints. For ordinary hammer pieces, snapping pauses while Infinity Hammer owns position control and has a position offset or frozen position.", null, new ConfigurationManagerAttributes { Order = 1000 }),
            synchronizedSetting: false);
        // Keep the original key so existing hammer spacing survives the split.
        _gridSnapSize = plugin.config(
            "04 - Placement Controls",
            "Grid Size",
            0.1f,
            new ConfigDescription("Hammer, blueprint and other non-cultivator grid spacing in meters (0.05 m steps).",
                new GridSizeRange(0.05f, 1f, 20f), new ConfigurationManagerAttributes { Order = 990 }),
            synchronizedSetting: false);
        _cultivatorGridSize = plugin.config(
            "04 - Placement Controls",
            "Cultivator Grid Size",
            1f,
            new ConfigDescription("Cultivator grid spacing in meters (0.5 m steps). Groundwork takes priority while its planting grid is active.",
                new GridSizeRange(1f, 10f, 2f), new ConfigurationManagerAttributes { Order = 985 }),
            synchronizedSetting: false);
        _placementAdjustEnabled = plugin.config(
            "04 - Placement Controls",
            "Position Adjust",
            HomesteadPlugin.Toggle.On,
            new ConfigDescription("If on, hammer pieces, Homestead blueprints, and area tools can be nudged directly with PgUp/PgDn and arrow keys without a modifier key. Position Control Priority selects which mod handles ordinary hammer pieces when Infinity Hammer compatibility is active. Homestead retains its own tools and previews.", null, new ConfigurationManagerAttributes { Order = 980 }),
            synchronizedSetting: false);
        _positionControlPriority = plugin.config(
            "04 - Placement Controls",
            "Position Control Priority",
            PositionControlPriority.Homestead,
            new ConfigDescription("Client-only priority for ordinary hammer position control when supported Infinity Hammer is loaded. Homestead (default) uses this mod's movement settings and suppresses Infinity Hammer position application and movement/freeze commands for ordinary hammer pieces, including when Position Adjust is off. InfinityHammer delegates position control to Infinity Hammer. Changes apply while playing. Infinity Hammer's stored offsets are preserved and can resume when switching back. Without Infinity Hammer, Homestead handles movement as usual. Rotation and Homestead-specific tools are unaffected.", null, new ConfigurationManagerAttributes { Order = 1010 }),
            synchronizedSetting: false);
        _placementAdjustHeightStep = plugin.config(
            "04 - Placement Controls",
            "Position Height Step",
            0.5f,
            new ConfigDescription("Client-only vertical offset step in meters for PgUp/PgDn while adjusting placement.", new AcceptableValueRange<float>(0.01f, 10f), new ConfigurationManagerAttributes { Order = 960 }),
            synchronizedSetting: false);
        _placementAdjustHorizontalStep = plugin.config(
            "04 - Placement Controls",
            "Position Horizontal Step",
            0.5f,
            new ConfigDescription("Client-only horizontal offset step in meters for arrow keys while adjusting placement.", new AcceptableValueRange<float>(0.01f, 10f), new ConfigurationManagerAttributes { Order = 970 }),
            synchronizedSetting: false);
        _largeStep = plugin.config(
            "04 - Placement Controls", "Position Large Step", 5f,
            new ConfigDescription("Distance in meters per arrow key or PgUp/PgDn press while holding the large step modifier. Independent of the normal horizontal and vertical steps.",
                new AcceptableValueRange<float>(0.01f, 10f), new ConfigurationManagerAttributes { Order = 958 }),
            synchronizedSetting: false);
        _largeStepModifier = plugin.config(
            "04 - Placement Controls", "Position Large Step Modifier", new KeyboardShortcut(KeyCode.LeftAlt),
            new ConfigDescription("Hold this key to use the large step for horizontal and vertical placement. Set to None to disable the shortcut.",
                null, new ConfigurationManagerAttributes { Order = 956 }),
            synchronizedSetting: false);
        _rotationDivisions = plugin.config(
            "04 - Placement Controls",
            "Rotation Divisions",
            "64, 32, 24, 16, 12, 8, 6",
            "Comma-separated divisions of a full turn (4–720). 8 = 45°, 12 = 30°, 16 = 22.5°, 32 = 11.25°, 64 = 5.625°. Starts at 16 if listed, otherwise the first valid value. Use one value for a fixed step. Applies to hammer pieces, blueprints and area tools. ComfyGizmo retains control of ordinary pieces.",
            order: 950,
            synchronizedSetting: false);
        LoadRotationDivisions();
        _rotationDivisions.SettingChanged += (_, _) => LoadRotationDivisions();
        _rotationStepModifier = plugin.config(
            "04 - Placement Controls", "Rotation Step Modifier", new KeyboardShortcut(KeyCode.LeftAlt),
            "Hold and scroll up for a larger rotation step or down for a smaller one while placing a piece or blueprint. Wraps at either end. Area tools retain their resize controls. Set to None to disable switching.",
            order: 945,
            synchronizedSetting: false);
        _xRotationModifier = plugin.config(
            "04 - Placement Controls", "X Rotation Modifier", new KeyboardShortcut(KeyCode.Mouse3),
            new ConfigDescription("Client-only modifier held with the wheel to rotate an ordinary hammer piece around its local X axis, using Rotation Step. Mouse3 is the first side button (shown as Mouse4 in the HUD). Ignored while ComfyGizmo is loaded. Set to None to disable.", null, new ConfigurationManagerAttributes { Order = 940 }),
            synchronizedSetting: false);
        _zRotationModifier = plugin.config(
            "04 - Placement Controls", "Z Rotation Modifier", new KeyboardShortcut(KeyCode.Mouse4),
            new ConfigDescription("Client-only modifier held with the wheel to rotate an ordinary hammer piece around its local Z axis, using Rotation Step. Mouse4 is the second side button (shown as Mouse5 in the HUD). X takes priority if both are held. Ignored while ComfyGizmo is loaded. Set to None to disable.", null, new ConfigurationManagerAttributes { Order = 930 }),
            synchronizedSetting: false);
        _copyRotationHotkey = plugin.config(
            "04 - Placement Controls", "Copy Rotation Hotkey", new KeyboardShortcut(KeyCode.LeftBracket),
            new ConfigDescription("Client-only hotkey that copies the aimed-at piece's complete rotation without changing the selected hammer piece. Ignored while ComfyGizmo is loaded. Set to None to disable.", null, new ConfigurationManagerAttributes { Order = 920 }),
            synchronizedSetting: false);
        _resetRotationHotkey = plugin.config(
            "04 - Placement Controls", "Reset Rotation Hotkey", new KeyboardShortcut(KeyCode.RightBracket),
            new ConfigDescription("Client-only hotkey that resets all three placement rotation axes to zero. Temporary rotation persists between ordinary hammer pieces and clears when leaving ordinary placement. Ignored while ComfyGizmo is loaded. Set to None to disable.", null, new ConfigurationManagerAttributes { Order = 910 }),
            synchronizedSetting: false);
    }

    private static void LoadRotationDivisions()
    {
        var values = new HashSet<int>();
        int first = 0;
        foreach (string token in _rotationDivisions.Value.Split(','))
        {
            if (!int.TryParse(token, out int divisions) || divisions is < 4 or > 720) continue;
            if (first == 0) first = divisions;
            values.Add(divisions);
        }

        // Descending divisions give ascending angles. Never write wheel input back to the cfg.
        if (values.Count == 0) values.Add(16);
        _divisions = values.OrderByDescending(n => n).ToArray();
        _initialDivisionIndex = Array.IndexOf(_divisions, values.Contains(16) ? 16 : first);
        ResetRotationDivision();
    }

    internal static void ResetRotationDivision() => _divisionIndex = _initialDivisionIndex;

    internal static void CycleRotationDivision(float scroll) =>
        _divisionIndex = (_divisionIndex + (scroll > 0 ? 1 : -1) + _divisions.Length) % _divisions.Length;
}

internal static class DvergrCircletConfig
{
    public const float MaxDurability = 100f;
    public const float PerItemMinMultiplier = 1f;

    private static ConfigEntry<HomesteadPlugin.Toggle> _extensionEnabled = null!;
    private static ConfigEntry<float> _fuelMinutes = null!;
    private static ConfigEntry<string> _repairStation = null!;
    private static ConfigEntry<float> _perItemMaxIntensityMultiplier = null!;
    private static ConfigEntry<float> _perItemMaxRangeMultiplier = null!;
    private static ConfigEntry<float> _perItemAdjustmentStep = null!;
    private static ConfigEntry<KeyboardShortcut> _toggleLightHotkey = null!;
    private static ConfigEntry<KeyboardShortcut> _adjustmentModifierKey = null!;

    public static bool ExtensionEnabled => _extensionEnabled.Value.IsOn();
    public static float FuelSeconds => Mathf.Max(1f, _fuelMinutes.Value) * 60f;
    public static string RepairStation => string.IsNullOrWhiteSpace(_repairStation.Value) ? "forge" : _repairStation.Value.Trim();
    public static float PerItemMaxIntensityMultiplier => Mathf.Max(PerItemMinMultiplier, Mathf.Clamp(_perItemMaxIntensityMultiplier.Value, 1f, 3f));
    public static float PerItemMaxRangeMultiplier => Mathf.Max(PerItemMinMultiplier, Mathf.Clamp(_perItemMaxRangeMultiplier.Value, 1f, 3f));
    public static float PerItemAdjustmentStep => Mathf.Clamp(_perItemAdjustmentStep.Value, 0.05f, 1f);
    public static KeyboardShortcut ToggleLightHotkey => _toggleLightHotkey.Value;
    public static KeyboardShortcut AdjustmentModifierKey => _adjustmentModifierKey.Value;
    public static string AdjustmentModifierLabel => ConfigValueHelpers.FormatShortcut(AdjustmentModifierKey);

    public static void Bind(HomesteadPlugin plugin)
    {
        _extensionEnabled = plugin.config(
            "03 - Dvergr Circlet",
            "Enabled",
            HomesteadPlugin.Toggle.On,
            new ConfigDescription(
                "If on, Homestead gives the Dvergr circlet per-item configurable light range, light intensity, durability drain while lit, and custom repair station support. If Circlet Extended is installed, Homestead leaves circlet handling to that mod.",
                null,
                new ConfigurationManagerAttributes { Order = 1000 }));
        _repairStation = plugin.config(
            "03 - Dvergr Circlet",
            "Repair Station",
            "forge",
            new ConfigDescription(
                "Crafting station required to repair the Dvergr circlet. Use the prefab name like forge, workbench, blackforge, or the localized station token like $piece_forge.",
                null,
                new ConfigurationManagerAttributes { Order = 990 }));
        _fuelMinutes = plugin.config(
            "03 - Dvergr Circlet",
            "Base Fuel Minutes",
            60f,
            new ConfigDescription(
                "How many minutes a full Dvergr circlet lasts at 1.0 light intensity and 1.0 light range. Higher intensity and range drain proportionally faster.",
                new AcceptableValueRange<float>(1f, 10000f),
                new ConfigurationManagerAttributes { Order = 980 }));
        _perItemMaxIntensityMultiplier = plugin.config(
            "03 - Dvergr Circlet",
            "Maximum Intensity Multiplier",
            2f,
            new ConfigDescription(
                "Highest brightness multiplier a player can set on an individual Dvergr circlet with hotkeys.",
                new AcceptableValueRange<float>(1f, 3f),
                new ConfigurationManagerAttributes { Order = 970 }));
        _perItemMaxRangeMultiplier = plugin.config(
            "03 - Dvergr Circlet",
            "Maximum Range Multiplier",
            2f,
            new ConfigDescription(
                "Highest range multiplier a player can set on an individual Dvergr circlet with hotkeys.",
                new AcceptableValueRange<float>(1f, 3f),
                new ConfigurationManagerAttributes { Order = 960 }));
        _perItemAdjustmentStep = plugin.config(
            "03 - Dvergr Circlet",
            "Adjustment Step",
            0.25f,
            new ConfigDescription(
                "Client-only brightness/range multiplier step used by Dvergr circlet hotkeys. 0.25 means 25% per key press.",
                new AcceptableValueRange<float>(0.05f, 1f),
                new ConfigurationManagerAttributes { Order = 930 }),
            synchronizedSetting: false);
        _adjustmentModifierKey = plugin.config(
            "03 - Dvergr Circlet",
            "Adjustment Modifier Key",
            new KeyboardShortcut(KeyCode.LeftShift),
            new ConfigDescription(
                "Client-only modifier held while using fixed arrow keys to adjust the equipped Dvergr circlet. Up/Down changes brightness, Right/Left changes range. Set to None to use arrow keys without a modifier.",
                null,
                new ConfigurationManagerAttributes { Order = 940 }),
            synchronizedSetting: false);
        _toggleLightHotkey = plugin.config(
            "03 - Dvergr Circlet",
            "Toggle Light Hotkey",
            new KeyboardShortcut(KeyCode.L),
            new ConfigDescription(
                "Client-only hotkey that toggles the equipped Dvergr circlet light on or off.",
                null,
                new ConfigurationManagerAttributes { Order = 950 }),
            synchronizedSetting: false);
    }
}

internal static class ModCompatibilityConfig
{
    private static ConfigEntry<HomesteadPlugin.Toggle> _requirePoVCameraNode = null!;
    private static ConfigEntry<HomesteadPlugin.Toggle> _requirePoVAreaRepairNode = null!;

    internal static bool RequirePoVCameraNode => _requirePoVCameraNode.Value.IsOn();
    internal static bool RequirePoVAreaRepairNode => _requirePoVAreaRepairNode.Value.IsOn();

    internal static void Bind(HomesteadPlugin plugin)
    {
        const string section = "99 - Mod Compatibility";
        _requirePoVCameraNode = plugin.config(section, "Require PoV Camera Node", HomesteadPlugin.Toggle.On,
            new ConfigDescription("When Path of Valheiman is installed, require Hugin's Flight to use Homestead's build camera. Turn Off to use the normal Homestead camera requirements.",
                null, new ConfigurationManagerAttributes { Order = 1000 }));
        _requirePoVAreaRepairNode = plugin.config(section, "Require PoV Area Repair Node", HomesteadPlugin.Toggle.On,
            new ConfigDescription("When Path of Valheiman is installed, require its repair-radius effect to use Homestead's area repair. Turn Off to use area repair without the passive. Homestead sets the repair radius in both cases.",
                null, new ConfigurationManagerAttributes { Order = 990 }));
    }
}

internal static class ConfigValueHelpers
{
    public static HashSet<string> SplitPrefabList(string value)
    {
        return (value ?? "")
            .Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim())
            .Where(item => item.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsShortcutHeld(KeyboardShortcut shortcut, bool allowUnbound)
    {
        if (shortcut.MainKey == KeyCode.None)
        {
            return allowUnbound;
        }

        return IsModifierKeyHeld(shortcut.MainKey) && shortcut.Modifiers.All(IsModifierKeyHeld);
    }

    public static bool IsWheelModifierHeld(KeyboardShortcut shortcut)
    {
        // Leave unrelated wheel chords (e.g. Infinity Hammer's Shift+Alt) alone.
        return IsShortcutHeld(shortcut, allowUnbound: false) &&
               Allows(KeyCode.LeftShift, KeyCode.RightShift) &&
               Allows(KeyCode.LeftControl, KeyCode.RightControl) &&
               Allows(KeyCode.LeftAlt, KeyCode.RightAlt);

        bool Allows(KeyCode left, KeyCode right) =>
            shortcut.MainKey == left || shortcut.MainKey == right || !IsModifierKeyHeld(left) ||
            shortcut.Modifiers.Contains(left) || shortcut.Modifiers.Contains(right);
    }

    public static bool IsShortcutDown(KeyboardShortcut shortcut)
    {
        return shortcut.MainKey != KeyCode.None &&
               shortcut.Modifiers.All(IsModifierKeyHeld) &&
               IsKeyDown(shortcut.MainKey);
    }

    public static string FormatShortcut(KeyboardShortcut shortcut)
    {
        if (shortcut.MainKey == KeyCode.None)
        {
            return "None";
        }

        List<string> parts = shortcut.Modifiers
            .Where(key => key != KeyCode.None)
            .Select(FormatKeyCode)
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .ToList();
        parts.Add(FormatKeyCode(shortcut.MainKey));

        return parts.Count == 0 ? "None" : string.Join("+", parts);
    }

    private static string FormatKeyCode(KeyCode key)
    {
        if (key == KeyCode.None)
        {
            return "";
        }

        string mouseButton = key switch
        {
            KeyCode.Mouse0 => "Mouse1",
            KeyCode.Mouse1 => "Mouse2",
            KeyCode.Mouse2 => "Mouse3",
            KeyCode.Mouse3 => "Mouse4",
            KeyCode.Mouse4 => "Mouse5",
            KeyCode.Mouse5 => "Mouse6",
            KeyCode.Mouse6 => "Mouse7",
            _ => ""
        };
        if (mouseButton.Length > 0)
        {
            return mouseButton;
        }

        if (key == KeyCode.LeftBracket) return "[";
        if (key == KeyCode.RightBracket) return "]";

        return key.ToString()
            .Replace("LeftControl", "Ctrl")
            .Replace("RightControl", "Ctrl")
            .Replace("LeftShift", "Shift")
            .Replace("RightShift", "Shift")
            .Replace("LeftAlt", "Alt")
            .Replace("RightAlt", "Alt");
    }

    private static bool IsModifierKeyHeld(KeyCode key)
    {
        return key switch
        {
            KeyCode.None => false,
            KeyCode.LeftControl or KeyCode.RightControl => Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl),
            KeyCode.LeftShift or KeyCode.RightShift => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift),
            KeyCode.LeftAlt or KeyCode.RightAlt => Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt),
            KeyCode.Mouse0 => Input.GetMouseButton(0),
            KeyCode.Mouse1 => Input.GetMouseButton(1),
            KeyCode.Mouse2 => Input.GetMouseButton(2),
            KeyCode.Mouse3 => Input.GetMouseButton(3),
            KeyCode.Mouse4 => Input.GetMouseButton(4),
            KeyCode.Mouse5 => Input.GetMouseButton(5),
            KeyCode.Mouse6 => Input.GetMouseButton(6),
            _ => Input.GetKey(key)
        };
    }

    private static bool IsKeyDown(KeyCode key)
    {
        return key switch
        {
            KeyCode.Mouse0 => Input.GetMouseButtonDown(0),
            KeyCode.Mouse1 => Input.GetMouseButtonDown(1),
            KeyCode.Mouse2 => Input.GetMouseButtonDown(2),
            KeyCode.Mouse3 => Input.GetMouseButtonDown(3),
            KeyCode.Mouse4 => Input.GetMouseButtonDown(4),
            KeyCode.Mouse5 => Input.GetMouseButtonDown(5),
            KeyCode.Mouse6 => Input.GetMouseButtonDown(6),
            _ => Input.GetKeyDown(key)
        };
    }
}

internal sealed class ConfigurationManagerAttributes
{
    [UsedImplicitly] public int? Order = null;
    [UsedImplicitly] public bool? Browsable = null;
    [UsedImplicitly] public Action<ConfigEntryBase>? CustomDrawer = null;

    internal string DisplaySection = "";
    private string _name = "";
    private string _description = "";
    private string _sectionId = "";
    private string _optionId = "";
    private bool _synced;

    // Config Manager reads these properties when it builds the settings list.
    [UsedImplicitly] public string Category => HomesteadLocalization.ConfigText("hs_cfg_section_" + _sectionId, DisplaySection);
    [UsedImplicitly] public int CategoryOrder { get; private set; }
    [UsedImplicitly] public string DispName => HomesteadLocalization.ConfigText("hs_cfg_name_" + _optionId, _name);
    [UsedImplicitly] public string Description => HomesteadLocalization.ConfigText("hs_cfg_desc_" + _optionId, _description)
        + " " + HomesteadLocalization.ConfigText(_synced ? "hs_cfg_synced" : "hs_cfg_client", Scope);

    private string Scope => _synced ? "[Synced with Server]" : "[Client Only]";

    internal static ConfigDescription Describe(string section, string key, ConfigDescription source, bool synced)
    {
        object[] tags = source.Tags;
        var display = tags.OfType<ConfigurationManagerAttributes>().FirstOrDefault();
        if (display == null)
        {
            display = new ConfigurationManagerAttributes();
            tags = tags.Append(display).ToArray();
        }

        // Option translations follow the persisted definition even when the menu groups it elsewhere.
        string sectionId = HomesteadLocalization.ConfigId(section);
        display._optionId = sectionId + "_" + HomesteadLocalization.ConfigId(key);
        if (display.DisplaySection.Length == 0) display.DisplaySection = section;
        display._sectionId = display.DisplaySection == section ? sectionId : HomesteadLocalization.ConfigId(display.DisplaySection);
        display._name = key;
        display._description = source.Description;
        display._synced = synced;
        if (int.TryParse(display.DisplaySection.Split(' ')[0], out int number)) display.CategoryOrder = -number;

        // Keep BepInEx's serialized description and ServerSync's definition language independent.
        return new ConfigDescription(source.Description + " " + display.Scope, source.AcceptableValues, tags);
    }
}

[AttributeUsage(AttributeTargets.Field)]
internal sealed class ConfigChoiceAttribute(string label) : System.ComponentModel.DescriptionAttribute(label)
{
    private readonly string _key = "hs_cfg_choice_" + HomesteadLocalization.ConfigId(label);
    public override string Description => HomesteadLocalization.ConfigText(_key, base.Description);
}
