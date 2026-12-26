param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$AssemblyPath
)

# Run after building Homestead. These checks use temporary files and do not start
# Unity, initialize the plugin, deploy the DLL, or open a player's saved data.
# Use pwsh (PowerShell 7); current Unity metadata requires netstandard 2.1.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $AssemblyPath = Join-Path $projectRoot "bin\$Configuration\Homestead.dll"
}
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$staticFlags = [Reflection.BindingFlags]'Static, Public, NonPublic'
$repository = $assembly.GetType('Homestead.ZoneBlueprintStoreDraftRepository', $true)
$format = $assembly.GetType('Homestead.ZoneBlueprintFileFormat', $true)

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

Assert-True (-not ($assembly.GetReferencedAssemblies() | Where-Object Name -eq 'Jotunn')) 'Final DLL still references Jotunn.'
$manifest = Get-Content -LiteralPath (Join-Path $projectRoot 'Thunderstore/manifest.json') -Raw | ConvertFrom-Json
Assert-True (-not ($manifest.dependencies | Where-Object { $_ -match 'Jotunn' })) 'Package still requires Jotunn.'
Assert-True ($manifest.dependencies -contains 'denikson-BepInExPack_Valheim-5.4.2360') 'Package BepInEx dependency does not match the supported loader.'
Write-Output 'PASS: final DLL/package dependencies without Jotunn'

Assert-True (-not ($assembly.GetReferencedAssemblies() | Where-Object Name -in @('ServerManager','ServerSync'))) 'Admin checks must work without an external admin plugin.'
$null = $assembly.GetType('ServerSync.ConfigSync+SendConfigsAfterLoginV2', $true)
$null = $assembly.GetType('ValheimAdminAccess.SyncedAdminAccess', $true)
Write-Output 'PASS: integrated admin access and ServerSync r2 with no external admin dependency'

# The old implementation truncated the GUID for long names and returned the
# same ID for multiple listings created in the same second.
$createId = $repository.GetMethod('CreateListingId', $staticFlags)
$ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$names = @('', 'small', ('a' * 16), ('a' * 17), ('a' * 47), ('a' * 48),
    ('a' * 49), ('a' * 64), ('a' * 128), ('a' * 48 + 'different'),
    ('한글' * 32), '///___...')
foreach ($name in $names) {
    for ($i = 0; $i -lt 40; $i++) {
        $id = [string]$createId.Invoke($null, @($name))
        Assert-True ($id.Length -le 64) 'Listing ID exceeds its existing 64-character limit.'
        Assert-True ($id -cmatch '^\d{14}_.*_[0-9a-f]{32}$') "Listing ID lost its full GUID: $id"
        Assert-True ($ids.Add($id)) "Listing ID collision: $id"
    }
}
Write-Output "PASS: $($ids.Count) listing IDs, including long and identical-prefix names"

# Keep the existing deep-copy guard executable without plugin startup.
$cloneProbe = $repository.GetMethod('ValidateCatalogCloneMapping', $staticFlags)
if ($cloneProbe) {
    $null = $cloneProbe.Invoke($null, @())
    Write-Output 'PASS: catalog clone mapping and mutable collection independence'
} else {
    Assert-True ($Configuration -eq 'Release') 'Debug catalog clone probe is missing.'
    Write-Output 'SKIP: catalog clone probe is compiled only in Debug'
}

$readFile = $format.GetMethod('ReadFile', $staticFlags)
$serialize = $format.GetMethod('Serialize', $staticFlags)
$deserialize = $format.GetMethod('Deserialize', $staticFlags)
$expectedSamples = @{
    'sample_001.blueprint' = @(63, 0)
    'sample_002.blueprint' = @(132, 0)
    'sample_003.blueprint' = @(236, 0)
    'sample_snap.blueprint' = @(4, 9)
}
foreach ($name in $expectedSamples.Keys) {
    [string]$samplePath = Join-Path $projectRoot "samples\$name"
    $sample = $readFile.Invoke($null, @($samplePath))
    Assert-True ($sample.Entries.Count -eq $expectedSamples[$name][0]) "Sample piece count changed: $name"
    Assert-True ($sample.SnapPoints.Count -eq $expectedSamples[$name][1]) "Sample snap count changed: $name"
    $text = $serialize.Invoke($null, @($sample))
    $roundTrip = $deserialize.Invoke($null, @($text, $sample.Name))
    Assert-True ($text -ceq $serialize.Invoke($null, @($roundTrip))) "Blueprint round trip changed: $name"
}
Write-Output 'PASS: all four sample blueprints and serialized round trips'

# The .blueprint samples use the line format. Exercise the merged YAML reader
# separately, including a real placement transform and a literal YAML keyword.
$yaml = $assembly.GetType('Homestead.HomesteadYaml', $true)
$placeType = $assembly.GetType('Homestead.ZoneBlueprintPlanPlaceRequest', $true)
$readPlace = $yaml.GetMethod('Deserialize', $staticFlags).MakeGenericMethod($placeType)
$writePlace = $yaml.GetMethod('Serialize', $staticFlags).MakeGenericMethod($placeType)
$placementYaml = @'
name: "null"
blueprintEncoding: gzip
anchor:
  pos: [-0.125, 2.75, 127.25]
  rot: [0, 0.707, 0, 0.707]
'@
$place = $readPlace.Invoke($null, @($placementYaml))
$place.BlueprintPayload = [byte[]](1, 2, 3)
$body = $writePlace.Invoke($null, @($place))
Assert-True ($body -cnotmatch 'blueprintPayload:') 'Binary blueprint data leaked into the YAML message.'
$received = $readPlace.Invoke($null, @($body))
Assert-True ($received.Name -ceq 'null' -and $received.Anchor.Pos[0] -eq -0.125 -and
    $received.Anchor.Rot[1] -eq [float]0.707) 'YAML changed a placement name or transform.'
Write-Output 'PASS: placement YAML preserves names and transforms and excludes binary data'

$tempDirectory = Join-Path ([IO.Path]::GetTempPath()) ('HomesteadRegression-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($tempDirectory)
try {
    [string]$catalogPath = Join-Path $tempDirectory 'catalog.yml'
    $readCatalog = $repository.GetMethod('ReadCatalogFile', $staticFlags)
    [IO.File]::WriteAllText($catalogPath, @'
version: 3
balances:
- sellerPlayerId: 910000000123456789
  sellerName: '건축가 #1'
  coins: 17
reservations:
- id: pending
  items:
  - prefabName: Wood
    amount: 287
'@)
    $catalog = $readCatalog.Invoke($null, @($catalogPath))
    $writeCatalog = $yaml.GetMethod('Serialize', $staticFlags).MakeGenericMethod($catalog.GetType())
    [IO.File]::WriteAllText($catalogPath, $writeCatalog.Invoke($null, @($catalog)))
    $saved = $readCatalog.Invoke($null, @($catalogPath))
    Assert-True ($saved.Version -eq 3 -and $saved.Balances[0].SellerPlayerId -eq 910000000123456789 -and
        $saved.Balances[0].SellerName -ceq '건축가 #1' -and $saved.Balances[0].Coins -eq 17 -and
        $saved.Reservations[0].Items[0].Amount -eq 287) 'Store catalog lost a balance or reservation.'
    Write-Output 'PASS: catalog YAML preserves player identity, balance and pending items'

    $blueprintType = $assembly.GetType('Homestead.ZoneBlueprintFile', $true)
    $blueprint = [Activator]::CreateInstance($blueprintType, $true)
    $blueprint.Name = 'original'
    $write = $format.GetMethod('WriteFile', $staticFlags, $null, @([string], $blueprintType), $null)
    $writeNew = $format.GetMethod('WriteNewFile', $staticFlags)
    Assert-True ($null -ne $writeNew) 'Create-only blueprint writer is missing.'
    [string]$path = Join-Path $tempDirectory 'draft.blueprint'
    $null = $writeNew.Invoke($null, @($path, $blueprint))
    $original = [IO.File]::ReadAllText($path)

    $blueprint.Name = 'replacement'
    $collisionRejected = $false
    try { $null = $writeNew.Invoke($null, @($path, $blueprint)) }
    catch {
        if ($_.Exception.GetBaseException() -isnot [IO.IOException]) { throw }
        $collisionRejected = $true
    }
    Assert-True $collisionRejected 'A new draft overwrote an existing file.'
    Assert-True ($original -ceq [IO.File]::ReadAllText($path)) 'A rejected draft changed the original file.'

    # Normal saves must retain their existing overwrite behavior.
    $null = $write.Invoke($null, @($path, $blueprint))
    Assert-True ($readFile.Invoke($null, @($path)).Name -ceq 'replacement') 'Normal blueprint replacement failed.'
    $replacement = [IO.File]::ReadAllText($path)

    # Inject an actual Windows filesystem failure during the replacement.
    $lock = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
    $writeRejected = $false
    try {
        $blueprint.Name = 'must not replace locked file'
        try { $null = $write.Invoke($null, @($path, $blueprint)) }
        catch {
            if ($_.Exception.GetBaseException() -isnot [IO.IOException]) { throw }
            $writeRejected = $true
        }
    } finally { $lock.Dispose() }
    Assert-True $writeRejected 'Expected the locked destination to reject replacement.'
    Assert-True ($replacement -ceq [IO.File]::ReadAllText($path)) 'Failed replacement changed the original file.'
    Assert-True (@(Get-ChildItem -LiteralPath $tempDirectory -Filter '*.tmp').Count -eq 0) 'Temporary blueprint writes leaked.'
    Write-Output 'PASS: create-only collision protection, ordinary replacement, and failed-write preservation'
} finally {
    # Only this newly created directory's files are removed; no recursive cleanup.
    Get-ChildItem -LiteralPath $tempDirectory -File | Remove-Item
    [IO.Directory]::Delete($tempDirectory)
}

$resources = $assembly.GetManifestResourceNames()
foreach ($name in $expectedSamples.Keys) {
    Assert-True ($resources -ccontains "Homestead.Samples.$name") "Embedded sample missing: $name"
}
foreach ($language in @('English', 'Korean')) {
    Assert-True ($resources -ccontains "Homestead.translations.$language.yml") "Embedded translation missing: $language"
}
Write-Output 'PASS: embedded blueprint and localization resources'
foreach ($target in @('StandaloneWindows64', 'StandaloneLinux64', 'StandaloneOSX')) {
    $bundle = $assembly.GetManifestResourceStream("Homestead.PlanPreview.$target.bundle")
    Assert-True ($null -ne $bundle) "Missing plan preview shader bundle for $target"
    try {
        $expected = (Get-FileHash -LiteralPath (Join-Path $projectRoot "assets/PlanPreviewDither/Bundles/$target.bundle")).Hash
        Assert-True ((Get-FileHash -InputStream $bundle).Hash -eq $expected) "Plan preview shader bundle mismatch for $target"
    } finally { $bundle.Dispose() }
}
Write-Output 'PASS: all three platform shader bundles in the final DLL match the built assets'

# Exercise the actual circlet update body with controlled Unity/input doubles.
# Only nullable/out-variable syntax is lowered for Windows PowerShell's compiler;
# production branch order, cleanup, synchronization and UI checks stay intact.
$circletSource = Get-Content -Raw -LiteralPath (Join-Path $projectRoot 'ZoneDvergrCirclet.cs')
$updateMatches = [regex]::Matches($circletSource,
    '(?s)internal static void Update\(\)\s*\{.*?\r?\n    \}(?=\s*private static bool Active)')
Assert-True ($updateMatches.Count -eq 1) 'Circlet update body could not be located.'
$updateBody = $updateMatches[0].Value.Replace('ItemDrop.ItemData?', 'ItemDrop.ItemData')
$updateBody = $updateBody.Replace('out ItemDrop.ItemData equipped', 'out equipped').Replace('item!;', 'item;')
$updateBody = $updateBody.Replace('bool active = Active;', 'ItemDrop.ItemData equipped; bool active = Active;')
Assert-True ([regex]::Matches($updateBody, 'ShouldBlockInput\(').Count -eq 1) 'Circlet input must not be queried early or more than once.'
$stateSource = Get-Content -Raw -LiteralPath (Join-Path $projectRoot 'ZoneDvergrCircletState.cs')
$loadState = [regex]::Match($stateSource, '(?s)private static CircletState LoadState\(.*?\r?\n    \}').Value
Assert-True ($loadState.Length -gt 0) 'Circlet state loader could not be located.'
$loadState = $loadState.Replace('ItemDrop.ItemData?', 'ItemDrop.ItemData')
$probeSource = @"
using System;
using System.Collections.Generic;
public static class HomesteadCircletInputProbe
{
    public static readonly List<string> Calls = new List<string>();
    public static bool Active, HasItem, ValidItem, BlockInput;
    public static bool Toggle;
    public static int ArrowMask;
    public static string SavedState;
    private enum KeyCode { UpArrow = 1, DownArrow = 2, RightArrow = 4, LeftArrow = 8 }
    private static class DvergrCircletConfig { internal const int ToggleLightHotkey = 0; }
    public sealed class Player
    {
        public static Player m_localPlayer;
        public bool Dead;
        public bool IsDead() { return Dead; }
        public object GetInventory() { return this; }
        public static implicit operator bool(Player player) { return player != null; }
    }
    private const string StateKey = "settings";
    private static class ItemDrop
    {
        internal sealed class ItemData
        {
            internal float m_durability = 1f;
            internal readonly Dictionary<string, string> m_customData = new Dictionary<string, string>();
        }
    }
    private sealed class CircletState
    {
        internal bool LightOn = true;
        internal bool HasFuel = true;
        internal float Intensity = 1f, Range = 1f;
    }
    private static bool TryGetEquippedDvergrCirclet(Player player, out ItemDrop.ItemData item)
    {
        item = HasItem ? new ItemDrop.ItemData() : null;
        return HasItem;
    }
    private static bool PatchItemData(ItemDrop.ItemData item, bool initializeDurability)
    { return item != null && ValidItem; }
    private static void CleanupFallbackVisuals() { Calls.Add("cleanup"); }
    $loadState
    private static CircletState LoadStateFromString(string settings)
    { Calls.Add("load"); return new CircletState { LightOn = settings != "off" }; }
    public static bool CheckFuel(string settings)
    {
        var item = new ItemDrop.ItemData();
        if (settings != null) item.m_customData[StateKey] = settings;
        foreach (float durability in new[] { 1f, 0f, 1f })
        {
            item.m_durability = durability;
            var state = LoadState(item);
            if (state.HasFuel != (durability > 0f) || state.LightOn != (settings != "off")) return false;
        }
        return true;
    }
    private static void EnsureLocalCircletVisual(Player player, ItemDrop.ItemData item, CircletState state)
    { Calls.Add("visual"); }
    private static void PublishLocalCircletState(Player player, ItemDrop.ItemData item, CircletState state)
    { Calls.Add(item == null ? "clear" : "publish"); }
    private static bool ShouldBlockInput() { Calls.Add("ui"); return BlockInput; }
    private static bool IsShortcutDownLenient(int shortcut) { Calls.Add("toggle"); return Toggle; }
    private static bool TryAdjustHotkey(KeyCode key, CircletState state, float intensityDelta, float rangeDelta)
    {
        Calls.Add(key.ToString());
        if ((ArrowMask & (int)key) == 0) return false;
        state.Intensity += intensityDelta;
        state.Range += rangeDelta;
        return true;
    }
    private static void SaveState(ItemDrop.ItemData item, CircletState state)
    {
        Calls.Add("save");
        SavedState = state.LightOn + ":" + state.Intensity + ":" + state.Range;
    }
    private static class HomesteadGameAccess
    {
        internal static void InventoryChanged(object inventory) { Calls.Add("inventory"); }
    }
    private static void ShowStateHud(CircletState state) { Calls.Add("hud"); }
    $updateBody
    public static string Run(bool active, bool playerPresent, bool dead, bool hasItem, bool validItem, bool blocked)
    {
        Calls.Clear(); SavedState = ""; Active = active; HasItem = hasItem; ValidItem = validItem; BlockInput = blocked;
        Player.m_localPlayer = playerPresent ? new Player { Dead = dead } : null;
        Update();
        return string.Join(",", Calls.ToArray());
    }
}
"@
Add-Type -TypeDefinition $probeSource
Assert-True ([HomesteadCircletInputProbe]::CheckFuel([NullString]::Value)) 'An untouched circlet must track depletion and repair.'
Assert-True ([HomesteadCircletInputProbe]::CheckFuel('on')) 'A configured circlet must track depletion and repair.'
Assert-True ([HomesteadCircletInputProbe]::CheckFuel('off')) 'Repair must preserve the manual light switch.'
Write-Output 'PASS: circlet durability tracks depletion and repair with default, on and off settings'
$circletCases = @(
    @{ Name = 'missing player / dedicated'; Args = @($true, $false, $false, $true, $true, $false); Expected = 'cleanup' },
    @{ Name = 'inactive'; Args = @($false, $true, $false, $true, $true, $false); Expected = 'clear,cleanup' },
    @{ Name = 'dead'; Args = @($true, $true, $true, $true, $true, $false); Expected = 'clear,cleanup' },
    @{ Name = 'unequipped'; Args = @($true, $true, $false, $false, $true, $false); Expected = 'clear,cleanup' },
    @{ Name = 'invalid item'; Args = @($true, $true, $false, $true, $false, $false); Expected = 'clear,cleanup' },
    @{ Name = 'UI open'; Args = @($true, $true, $false, $true, $true, $true); Expected = 'load,visual,publish,ui' },
    @{ Name = 'gameplay without input'; Args = @($true, $true, $false, $true, $true, $false); Expected = 'load,visual,publish,ui,toggle,UpArrow,DownArrow,RightArrow,LeftArrow' }
)
foreach ($case in $circletCases) {
    $a = $case.Args
    $actual = [HomesteadCircletInputProbe]::Run($a[0], $a[1], $a[2], $a[3], $a[4], $a[5])
    Assert-True ($actual -ceq $case.Expected) "Circlet guard/cleanup/sync order changed for $($case.Name): $actual"
}
Write-Output 'PASS: seven circlet input contexts, no premature UI access, and preserved cleanup/visual/sync order'
$circletActions = @(
    @{ Name = 'toggle'; Toggle = $true; Arrows = 0; Blocked = $false; Queries = 'toggle'; Saved = 'False:1:1' },
    @{ Name = 'toggle takes precedence over arrows'; Toggle = $true; Arrows = 15; Blocked = $false; Queries = 'toggle'; Saved = 'False:1:1' },
    @{ Name = 'intensity up takes precedence'; Toggle = $false; Arrows = 15; Blocked = $false; Queries = 'toggle,UpArrow'; Saved = 'True:2:1' },
    @{ Name = 'intensity down'; Toggle = $false; Arrows = 2; Blocked = $false; Queries = 'toggle,UpArrow,DownArrow'; Saved = 'True:0:1' },
    @{ Name = 'range up'; Toggle = $false; Arrows = 4; Blocked = $false; Queries = 'toggle,UpArrow,DownArrow,RightArrow'; Saved = 'True:1:2' },
    @{ Name = 'range down'; Toggle = $false; Arrows = 8; Blocked = $false; Queries = 'toggle,UpArrow,DownArrow,RightArrow,LeftArrow'; Saved = 'True:1:0' },
    @{ Name = 'UI blocks all actions'; Toggle = $true; Arrows = 15; Blocked = $true; Queries = ''; Saved = '' }
)
foreach ($case in $circletActions) {
    [HomesteadCircletInputProbe]::Toggle = $case.Toggle
    [HomesteadCircletInputProbe]::ArrowMask = $case.Arrows
    $actual = [HomesteadCircletInputProbe]::Run($true, $true, $false, $true, $true, $case.Blocked)
    $expected = 'load,visual,publish,ui'
    if (-not $case.Blocked) { $expected += ',' + $case.Queries + ',save,inventory,visual,publish,hud' }
    Assert-True ($actual -ceq $expected) "Circlet action order/count changed for $($case.Name): $actual"
    Assert-True ([HomesteadCircletInputProbe]::SavedState -ceq $case.Saved) "Circlet persisted state changed for $($case.Name)"
}
Write-Output 'PASS: seven circlet action cases, toggle/arrow priority, and one ordered save/notify/visual/sync/HUD sequence'
Write-Output 'Regression checks passed. Unity and multiplayer behavior require in-game validation.'
