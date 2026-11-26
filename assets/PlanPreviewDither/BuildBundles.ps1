param([Parameter(Mandatory)][string]$UnityEditor)
$ErrorActionPreference = 'Stop'
$project = Join-Path ([IO.Path]::GetTempPath()) ('HomesteadPlanShader-' + [guid]::NewGuid().ToString('N'))
$out = Join-Path $PSScriptRoot 'Bundles'
New-Item -ItemType Directory -Path "$project/Assets/Editor","$project/Packages","$project/ProjectSettings",$out -Force | Out-Null
[IO.File]::WriteAllText("$project/Packages/manifest.json", '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0"}}')
[IO.File]::WriteAllText("$project/ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.0.61f1`n")
Copy-Item -LiteralPath "$PSScriptRoot/PlanPreviewDither.shader","$PSScriptRoot/PlanPreviewDither.shader.meta" -Destination "$project/Assets"
Copy-Item -LiteralPath "$PSScriptRoot/BuildPlanDither.cs.txt" -Destination "$project/Assets/Editor/BuildPlanDither.cs"
foreach ($spec in @(@('Win64','StandaloneWindows64'),@('Linux64','StandaloneLinux64'),@('OSXUniversal','StandaloneOSX'))) {
    $arg, $target = $spec
    $log = "$project/$target.log"
    $process = Start-Process -FilePath $UnityEditor -ArgumentList "-batchmode -nographics -quit -projectPath `"$project`" -buildTarget $arg -executeMethod BuildPlanDither.Run -logFile `"$log`"" -WindowStyle Hidden -PassThru -Wait
    if ($process.ExitCode -ne 0 -or (Select-String -LiteralPath $log -Pattern "is disabled in the build" -Quiet) -or !(Test-Path -LiteralPath "$project/$target/plandither")) { throw "Shader build failed. See $log" }
}
foreach ($target in @('StandaloneWindows64','StandaloneLinux64','StandaloneOSX')) {
    Copy-Item -LiteralPath "$project/$target/plandither" -Destination "$out/$target.bundle" -Force
}
