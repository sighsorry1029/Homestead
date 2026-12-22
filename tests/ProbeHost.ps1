# All Homestead variants share the manager's per-role lease. Each run gets fresh plugins and evidence.
function Start-HomesteadScenario {
    param(
        [Parameter(Mandatory)][string]$Project,
        [Parameter(Mandatory)][ValidateSet('HomesteadProbe','ClientDiagnostics','UnloadReview')][string]$Name,
        [Parameter(Mandatory)][ValidateSet('Client','Server')][string]$Role,
        [Parameter(Mandatory)][string]$ClientInstall,
        [string]$ServerInstall,
        [Parameter(Mandatory)][scriptblock]$Stage,
        [string[]]$Options,
        [string]$WorldName = 'HomesteadCompatibility'
    )
    $gt = Join-Path $Project 'GameTest'
    . (Join-Path $gt 'tools/Scenario.ps1')
    $mode = if ($Role -eq 'server') { 'Server' } else { 'Client' }
    $prepare = @{ GameTest=$gt; Name=$Name; Mode=$mode; Native=$true; ClientSource=$ClientInstall; Loader=$ClientInstall }
    if ($mode -eq 'Server') { $prepare.ServerSource = $ServerInstall }
    $process = $null
    $session = Enter-ValheimScenario @prepare
    try {
        $runtime = $session.$mode
        $logs = Join-Path $session.LogRoot $mode
        $save = Join-Path $session.SaveRoot $mode
        $capture = Join-Path $session.CaptureRoot $mode
        [void][IO.Directory]::CreateDirectory($capture)
        $reportName = if ($Name -eq 'UnloadReview') { 'unload-review.txt' } else { 'probe.txt' }
        $initial = @(Get-ChildItem -LiteralPath "$runtime/BepInEx/plugins" -Force)
        if ($initial.Count -ne 1 -or $initial[0].PSIsContainer -or $initial[0].Name -ne 'ValheimTestManager.Offline.dll') {
            throw "Expected only the VTM offline adapter in the plugin folder under $runtime."
        }
        $adapterHash = (Get-FileHash -LiteralPath $initial[0].FullName -Algorithm SHA256).Hash
        & $Stage $runtime $logs
        if ((Get-FileHash -LiteralPath $initial[0].FullName -Algorithm SHA256).Hash -ne $adapterHash) {
            throw 'The Homestead fixture replaced the VTM offline adapter.'
        }
        Set-Content -LiteralPath "$logs/homestead-probe.enabled" -Encoding ascii -Value $Name
        $exe = if ($mode -eq 'Server') { 'valheim_server.exe' } else { 'valheim.exe' }
        $launch = @('-nosound','-homestead-session',$session.Id,'-savedir',('"' + $save + '"'),'-logFile',('"' + "$logs/unity.log" + '"')) + $Options
        if ($mode -eq 'Server') {
            $launch += @('-nographics','-name','HomesteadCompatibility','-port',$session.Port,
                '-world',$WorldName,'-password',[guid]::NewGuid().ToString('N'),'-public','0')
        }
        $process = Start-Process -FilePath (Join-Path $runtime $exe) -WorkingDirectory $runtime -ArgumentList $launch -WindowStyle Hidden -PassThru
        Set-Content -LiteralPath "$logs/process-id.txt" -Value $process.Id -Encoding ascii
        [pscustomobject]@{ Pid=$process.Id; Root=$runtime; Report=(Join-Path $logs $reportName); Logs=$logs
            Captures=$capture; Saves=$save; Port=$session.Port; RunId=$session.Id }
    } finally {
        if ($null -ne $process) { Exit-ValheimScenario -Session $session -Process $process }
        else { Exit-ValheimScenario -Session $session }
    }
}
