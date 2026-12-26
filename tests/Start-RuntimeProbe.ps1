param(
    [ValidateSet('client', 'server')][string]$Role = 'server',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [string]$ClientInstall = 'C:/Program Files (x86)/Steam/steamapps/common/Valheim',
    [string]$ServerInstall = 'D:/SteamLibrary/steamapps/common/Valheim dedicated server',
    [string]$ConfigManagerAssemblyPath,
    [switch]$UiOnly,
    [switch]$IconOnly,
    [switch]$CameraTooltipOnly,
    [switch]$PlacementOnly,
    [switch]$GridOnly,
    [string]$GroundworkAssemblyPath,
    [switch]$RotationOnly,
    [switch]$InfinityHammerOnly,
    [string]$InfinityHammerAssemblyPath,
    [switch]$ZenRedecorateOnly,
    [string]$ZenRedecorateAssemblyPath,
    [switch]$ClanOnly,
    [string]$ClanAssemblyPath,
    [switch]$PathOfValheimanOnly,
    [switch]$HammerModeOnly,
    [switch]$HammerMenuOnly,
    [string]$HammerMenuModProfile,
    [string]$SeneaLApiAssemblyPath,
    [string]$PathOfValheimanAssemblyPath,
    [string]$GizmoAssemblyPath,
    [string]$PlantEasilyAssemblyPath,
    [string]$AssemblyPath,
    [switch]$CraftFromOnly,
    [string]$CraftFromAssemblyPath,
    [string]$AzuCraftyBoxesAssemblyPath,
    [int]$Width = 1280,
    [int]$Height = 720
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
if ($ConfigManagerAssemblyPath) {
    if ($Role -ne 'client' -or ($PSBoundParameters.Keys -like '*Only')) { throw 'The configuration localization probe requires a separate client.' }
    $ConfigManagerAssemblyPath = (Resolve-Path -LiteralPath $ConfigManagerAssemblyPath).Path
}
if ($AzuCraftyBoxesAssemblyPath) {
    if (-not $CraftFromOnly -or $CraftFromAssemblyPath) { throw 'Use the isolated material probe with one provider at a time.' }
    if (-not (Test-Path -LiteralPath $AzuCraftyBoxesAssemblyPath -PathType Leaf)) { throw 'AzuCraftyBoxes DLL not found.' }
}
if ($CraftFromOnly) {
    if ($UiOnly -or $IconOnly -or $CameraTooltipOnly -or $PlacementOnly -or $GridOnly -or $RotationOnly -or $InfinityHammerOnly -or $ZenRedecorateOnly -or $ClanOnly -or $PathOfValheimanOnly -or $HammerModeOnly) { throw 'CFC material probe must run separately.' }
    if ($CraftFromAssemblyPath -and -not (Test-Path -LiteralPath $CraftFromAssemblyPath -PathType Leaf)) { throw 'CFC DLL not found.' }
}
if ($HammerModeOnly) {
    if ($PathOfValheimanOnly -or $ClanOnly -or $ZenRedecorateOnly -or $InfinityHammerOnly -or $RotationOnly -or $PlacementOnly -or $GridOnly -or $CameraTooltipOnly -or $UiOnly -or $IconOnly) { throw 'Hammer mode probe must run separately.' }
}
if ($PathOfValheimanOnly) {
    if ($ClanOnly -or $ZenRedecorateOnly -or $InfinityHammerOnly -or $RotationOnly -or $PlacementOnly -or $GridOnly -or $CameraTooltipOnly -or $UiOnly -or $IconOnly) { throw 'Path of Valheiman probe must run separately.' }
    if (-not (Test-Path -LiteralPath $PathOfValheimanAssemblyPath -PathType Leaf)) { throw 'Supply the original Path of Valheiman DLL.' }
}
$loadInfinityHammer = $InfinityHammerOnly -or ($ZenRedecorateOnly -and $InfinityHammerAssemblyPath)
if ($loadInfinityHammer) {
    if ($Role -ne 'client' -or $RotationOnly -or $PlacementOnly -or $GridOnly -or $CameraTooltipOnly -or $UiOnly -or $IconOnly -or ($InfinityHammerOnly -and $ZenRedecorateOnly)) { throw 'Infinity Hammer probe requires a separate graphical client.' }
    if (-not (Test-Path -LiteralPath $InfinityHammerAssemblyPath -PathType Leaf)) { throw 'Supply the Infinity Hammer DLL.' }
    $pluginRoot = Split-Path -Parent (Split-Path -Parent $InfinityHammerAssemblyPath)
    $infinityDependencies = @(
        (Join-Path $pluginRoot 'JereKuusela-Server_devcommands/ServerDevcommands.dll'),
        (Join-Path $pluginRoot 'JereKuusela-World_Edit_Commands/WorldEditCommands.dll')
    )
    foreach ($dependency in $infinityDependencies) { if (-not (Test-Path -LiteralPath $dependency -PathType Leaf)) { throw "Missing dependency: $dependency" } }
}
if ($ZenRedecorateOnly) {
    if ($Role -ne 'client' -or $InfinityHammerOnly -or $RotationOnly -or $PlacementOnly -or $GridOnly -or $CameraTooltipOnly -or $UiOnly -or $IconOnly) { throw 'ZenRedecorate probe requires a separate graphical client.' }
    if (-not (Test-Path -LiteralPath $ZenRedecorateAssemblyPath -PathType Leaf)) { throw 'Supply the ZenRedecorate DLL.' }
    $zenPluginRoot = Split-Path -Parent (Split-Path -Parent $ZenRedecorateAssemblyPath)
    $zenDependencies = @(
        (Join-Path $zenPluginRoot 'ZenDragon-Zen_ModLib/Zen.ModLib.dll'),
        (Join-Path $zenPluginRoot 'ValheimModding-Jotunn/Jotunn.dll')
    )
    foreach ($dependency in $zenDependencies) { if (-not (Test-Path -LiteralPath $dependency -PathType Leaf)) { throw "Missing dependency: $dependency" } }
}
if ($RotationOnly) {
    if ($Role -ne 'client' -or $PlacementOnly -or $GridOnly) { throw 'The rotation probe requires a separate graphical client.' }
    if ($GizmoAssemblyPath -and -not (Test-Path -LiteralPath $GizmoAssemblyPath -PathType Leaf)) { throw 'Gizmo DLL not found.' }
}
if ($GridOnly) {
    if ($Role -ne 'client' -or $PlacementOnly) { throw 'The standalone grid probe requires a client without PlacementOnly.' }
}
if ($PlacementOnly) {
    if ($Role -ne 'client') { throw 'The placement probe requires a graphical client.' }
    if (-not (Test-Path -LiteralPath $PlantEasilyAssemblyPath -PathType Leaf)) { throw 'Supply the PlantEasily DLL for the placement probe.' }
}
if ($ClanOnly) {
    if ($ZenRedecorateOnly -or $InfinityHammerOnly -or $RotationOnly -or $PlacementOnly -or $GridOnly -or $CameraTooltipOnly -or $UiOnly -or $IconOnly) { throw 'Clan probe must run separately.' }
    if ($ClanAssemblyPath -and -not (Test-Path -LiteralPath $ClanAssemblyPath -PathType Leaf)) { throw 'Clan DLL not found.' }
}
if ($HammerMenuOnly) {
    if ($Role -ne 'client') { throw 'Hammer menu verification requires a graphical client.' }
}
. (Join-Path $PSScriptRoot 'ProbeHost.ps1')
$stage = {
    param($root, $logs)
    if ([string]::IsNullOrWhiteSpace($AssemblyPath)) { $AssemblyPath = "$project/bin/$Configuration/Homestead.dll" }
    Copy-Item -LiteralPath $AssemblyPath -Destination "$root/BepInEx/plugins/Homestead.dll" -Force
    if ($ConfigManagerAssemblyPath) {
        Copy-Item -LiteralPath $ConfigManagerAssemblyPath -Destination "$root/BepInEx/plugins/ConfigManager.dll"
        $pack = [IO.Directory]::CreateDirectory("$root/BepInEx/plugins/Translations")
        [void][IO.Directory]::CreateDirectory("$root/BepInEx/config")
        $grid = 'hs_cfg_name_04placementcontrols_gridsize'
        Set-Content "$root/BepInEx/plugins/Homestead.German.yml" -Encoding ascii -Value "${grid}: bundled"
        Set-Content "$pack/homestead.GERMAN.YML" -Encoding ascii -Value "${grid}: pack","hs_cfg_choice_on: Ein"
        Set-Content "$root/BepInEx/config/Homestead.German.yml" -Encoding ascii -Value "${grid}: Raster"
    }
    if ($CraftFromAssemblyPath) { Copy-Item -LiteralPath $CraftFromAssemblyPath -Destination "$root/BepInEx/plugins/CraftFrom.dll" -Force }
    if ($AzuCraftyBoxesAssemblyPath) { Copy-Item -LiteralPath $AzuCraftyBoxesAssemblyPath -Destination "$root/BepInEx/plugins/AzuCraftyBoxes.dll" -Force }
    Copy-Item -LiteralPath "$project/tests/RuntimeProbe/bin/Debug/net48/RuntimeProbe.dll" -Destination "$root/BepInEx/plugins" -Force
    if ($HammerMenuOnly -and $HammerMenuModProfile) {
        $fixture = Join-Path $HammerMenuModProfile 'BepInEx'
        $layoutDll = "$fixture/plugins/sighsorry-DataForge/DataForge.dll"
        if (-not (Test-Path -LiteralPath $layoutDll)) { $layoutDll = "$fixture/plugins/DataForge.dll" }
        Copy-Item -LiteralPath $layoutDll -Destination "$root/BepInEx/plugins" -Force
        if ($SeneaLApiAssemblyPath) {
            $uiFolder = "$fixture/plugins/seneaL-SeneaL_UI/SeneaL-UI"
            if (-not (Test-Path -LiteralPath $uiFolder)) { $uiFolder = "$fixture/plugins/SeneaL-UI" }
            Copy-Item -LiteralPath $SeneaLApiAssemblyPath -Destination "$root/BepInEx/plugins" -Force
            Copy-Item -LiteralPath $uiFolder -Destination "$root/BepInEx/plugins" -Recurse -Force
        }
        New-Item -ItemType Directory -Force -Path "$root/BepInEx/config/DataForge" | Out-Null
        Copy-Item -LiteralPath "$fixture/config/DataForge/hammerLayout.on.yml" -Destination "$root/BepInEx/config/DataForge" -Force
    }
    if ($GridOnly -and $GroundworkAssemblyPath) { Copy-Item -LiteralPath $GroundworkAssemblyPath -Destination "$root/BepInEx/plugins/Groundwork.dll" -Force }
    if ($PlacementOnly) { Copy-Item -LiteralPath $PlantEasilyAssemblyPath -Destination "$root/BepInEx/plugins/Advize_PlantEasily.dll" -Force }
    if ($ClanOnly -and $ClanAssemblyPath) { Copy-Item -LiteralPath $ClanAssemblyPath -Destination "$root/BepInEx/plugins/Clan.dll" -Force }
    if ($RotationOnly -and $GizmoAssemblyPath) { Copy-Item -LiteralPath $GizmoAssemblyPath -Destination "$root/BepInEx/plugins/ComfyGizmo.dll" -Force }
    if ($loadInfinityHammer) {
        Copy-Item -LiteralPath $InfinityHammerAssemblyPath -Destination "$root/BepInEx/plugins/InfinityHammer.dll" -Force
        foreach ($dependency in $infinityDependencies) { Copy-Item -LiteralPath $dependency -Destination "$root/BepInEx/plugins" -Force }
    }
    if ($ZenRedecorateOnly) {
        Copy-Item -LiteralPath $ZenRedecorateAssemblyPath -Destination "$root/BepInEx/plugins/ZenRedecorate.dll" -Force
        foreach ($dependency in $zenDependencies) { Copy-Item -LiteralPath $dependency -Destination "$root/BepInEx/plugins" -Force }
    }
    Copy-Item -LiteralPath "$project/samples/sample_001.blueprint" -Destination "$logs/probe.blueprint" -Force
    if ($PathOfValheimanOnly) { Set-Content -LiteralPath "$logs/pov-path.txt" -Value $PathOfValheimanAssemblyPath -Encoding UTF8 }
    if ($IconOnly) {
        # Earlier runs used user-provided examples alongside the client. Keep them as read-only inputs.
        $fixtures = Join-Path $project 'artifacts/runtime-client/icon-fixtures'
        if (Test-Path -LiteralPath $fixtures -PathType Container) {
            [void][IO.Directory]::CreateDirectory("$logs/icon-fixtures")
            Get-ChildItem -LiteralPath $fixtures -File -Filter '*.blueprint' | Copy-Item -Destination "$logs/icon-fixtures"
        }
    }
}
$arguments = @()
if ($ConfigManagerAssemblyPath) { $arguments += '-homestead-config-probe' }
if (-not $HammerMenuOnly) { $arguments += '-batchmode' } # SeneaL disables its UI in batch mode.
if ($UiOnly) { $arguments += '-homestead-ui-probe' }
if ($IconOnly) { $arguments += '-homestead-icon-probe' }
if ($CameraTooltipOnly) { $arguments += '-homestead-camera-tooltip-probe' }
if ($PlacementOnly) { $arguments += '-homestead-placement-probe' }
if ($GridOnly) { $arguments += '-homestead-grid-probe' }
if ($GridOnly -and $GroundworkAssemblyPath) { $arguments += '-homestead-expect-groundwork' }
if ($RotationOnly) { $arguments += '-homestead-rotation-probe' }
if ($InfinityHammerOnly) { $arguments += '-homestead-infinityhammer-probe' }
if ($ZenRedecorateOnly) { $arguments += '-homestead-zen-probe' }
if ($ClanOnly) { $arguments += '-homestead-clan-probe' }
if ($PathOfValheimanOnly) { $arguments += '-homestead-pov-probe' }
if ($HammerModeOnly) { $arguments += '-homestead-hammer-probe' }
if ($HammerMenuOnly) { $arguments += '-homestead-hammer-menu-probe' }
if ($HammerMenuOnly -and $HammerMenuModProfile) {
    $arguments += '-homestead-expect-dataforge'
    if ($SeneaLApiAssemblyPath) { $arguments += '-homestead-expect-seneal-dataforge' }
}
if ($CraftFromOnly) { $arguments += '-homestead-craftfrom-probe' }
if ($CraftFromOnly -and $CraftFromAssemblyPath) { $arguments += '-homestead-expect-craftfrom' }
if ($AzuCraftyBoxesAssemblyPath) { $arguments += '-homestead-expect-azu' }
if ($Role -eq 'client') {
    $arguments += @('-screen-fullscreen','0','-screen-width',$Width,'-screen-height',$Height)
}
$world = if ($CraftFromOnly) { 'HomesteadCraftFrom-' + [guid]::NewGuid().ToString('N') } else { 'HomesteadCompatibility' }
Start-HomesteadScenario -Name HomesteadProbe -Project $project -Role $Role -ClientInstall $ClientInstall -ServerInstall $ServerInstall -Options $arguments -WorldName $world -Stage $stage
