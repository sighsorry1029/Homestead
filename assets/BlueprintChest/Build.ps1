param(
    [string]$Unity = 'C:\Program Files\Unity\Hub\Editor\6000.0.61f1\Editor\Unity.exe',
    [string]$Template = "$HOME\Documents\vunity\ValheimTemplate",
    [string]$AudioSource = "$HOME\Documents\vunity\Valheim-1.0.32-b27032906\Assets\AudioClip",
    [string]$GameManaged = 'C:\Program Files (x86)\Steam\steamapps\common\Valheim\valheim_Data\Managed',
    [ValidateSet('Win64','Linux64','OSXUniversal')][string[]]$Targets = @('Win64','Linux64','OSXUniversal'),
    [switch]$PrepareOnly
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$project = "$root/artifacts/DraftingChest/Unity61"
$gameHash = (Get-FileHash -LiteralPath "$GameManaged/assembly_valheim.dll").Hash
if ($gameHash -ne '9D03AE0E9A4C3C891EAB1A2981B8892D43A8C5654F272864276EBBB12D8CC25C' -or
    $gameHash -ne (Get-FileHash -LiteralPath "$Template/Assets/_Template/Assemblies/assembly_valheim.dll").Hash) {
    throw "Use the original 1.0.32 b27032906 Managed directory and matching template."
}
if (Test-Path "$project/Temp/UnityLockfile") {
    # Batch mode can leave a closed lock file on compile failure. Let Unity recover it.
    try { [IO.File]::Open("$project/Temp/UnityLockfile",'Open','Read','None').Dispose() }
    catch { throw "Unity project in use: $project" }
}
if (!(Test-Path "$project/ProjectSettings/ProjectVersion.txt")) {
    New-Item -ItemType Directory -Force -Path "$project/Assets/Editor","$project/ProjectSettings","$project/Packages" | Out-Null
    Copy-Item -LiteralPath "$Template/Assets/_Template" -Destination "$project/Assets" -Recurse
    Copy-Item -LiteralPath "$Template/ProjectSettings/TagManager.asset" -Destination "$project/ProjectSettings"
    $deps = (Get-Content "$Template/Packages/manifest.json" -Raw | ConvertFrom-Json).dependencies
    $packages = @{}
    foreach ($p in $deps.PSObject.Properties) {
        if ($p.Name -like 'com.unity.modules.*' -or $p.Name -in 'com.unity.ugui','com.unity.inputsystem','com.unity.ai.navigation') {
            $packages[$p.Name]=$p.Value
        }
    }
    [IO.File]::WriteAllText("$project/Packages/manifest.json",(@{dependencies=$packages}|ConvertTo-Json))
    [IO.File]::WriteAllText("$project/ProjectSettings/ProjectVersion.txt","m_EditorVersion: 6000.0.61f1")
}
if (!$PrepareOnly) {
    $editorAssembly = @{
        name='Homestead.ChestBuilder'
        includePlatforms=@('Editor')
        overrideReferences=$true
        precompiledReferences=@('assembly_valheim.dll','assembly_utils.dll','assembly_guiutils.dll','Splatform.dll')
    }
    [IO.File]::WriteAllText("$project/Assets/Editor/Homestead.ChestBuilder.asmdef",($editorAssembly|ConvertTo-Json))
    foreach($file in Get-ChildItem $PSScriptRoot -Filter '*.cs.txt') {
        Copy-Item -LiteralPath $file.FullName -Destination "$project/Assets/Editor/$($file.BaseName)" -Force
    }
    Copy-Item -Path "$PSScriptRoot/*.shader" -Destination "$project/Assets" -Force
    Copy-Item -LiteralPath "$PSScriptRoot/Audio/FinishAir.wav" -Destination "$project/Assets/FinishAir.wav" -Force
    $audio = New-Item -ItemType Directory -Force -Path "$project/Assets/VanillaSfx"
    $clips = @('Crash_WoodBeam5_1')
    foreach ($bank in @{
        'UI_Build_Wood_' = 5; 'UI_Build_Wood_Break_M_' = 4
        'Obliterator_Hatch_Open_' = 3; 'Obliterator_Hatch_Close_' = 3; 'Pickup_Coins' = 4
    }.GetEnumerator()) {
        foreach ($i in 1..$bank.Value) { $clips += '{0}{1:00}' -f $bank.Key,$i }
    }
    foreach ($clip in $clips) {
        Copy-Item -LiteralPath "$AudioSource/$clip.ogg" -Destination $audio.FullName -Force
    }
}
foreach ($target in $Targets) {
    $log="$project/$target.log"
    $method = if ($PrepareOnly) { '' } else { '-executeMethod BuildChest.Run' }
    $process = Start-Process -FilePath $Unity -ArgumentList "-batchmode -nographics -quit -projectPath ""$project"" -buildTarget $target $method -logFile ""$log""" -WindowStyle Hidden -PassThru
    $process.WaitForExit()
    if ($process.ExitCode -ne 0 -or (Select-String -LiteralPath $log -Pattern 'is disabled in the build|error CS\d+|Shader error in' -Quiet)) {
        throw "Failed to build $target. See $log"
    }
    if (!$PrepareOnly) {
        $platform = @{Win64='StandaloneWindows64';Linux64='StandaloneLinux64';OSXUniversal='StandaloneOSX'}[$target]
        if (!(Select-String -LiteralPath $log -SimpleMatch "Built blueprint chest $platform" -Quiet)) {throw "Missing output. See $log"}
        New-Item -ItemType Directory "$PSScriptRoot/Bundles" -Force | Out-Null
        Copy-Item -LiteralPath "$project/$platform/hsdraftingchest" -Destination "$PSScriptRoot/Bundles/$platform.bundle" -Force
        Get-Item "$PSScriptRoot/Bundles/$platform.bundle" | Select-Object Name,Length
    }
}
