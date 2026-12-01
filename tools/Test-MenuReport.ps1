#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Binary,[Parameter(Mandatory)][string]$GameRoot,[Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $OutputDirectory){throw 'Choose a new output directory.'}
New-Item -ItemType Directory -Path $OutputDirectory|Out-Null
$checks=0
function Assert-Report([bool]$Condition,[string]$Message){if(!$Condition){throw $Message};$script:checks++}
$reports=@{}
foreach($name in @('plain','moved','chain-player','unknown','missing')){
    $folder=Join-Path $OutputDirectory $name
    New-Item -ItemType Directory -Path $folder|Out-Null
    $requirements=@('Noodle Extensions');if($name -eq 'unknown'){$requirements+='Unverified Extension'}
    @{version='4.0.1';audio=@{bpm=120;songDuration=12};difficultyBeatmaps=@(@{characteristic='Standard';difficulty='Expert';beatmapDataFilename='map.dat';customData=@{requirements=$requirements}})}|ConvertTo-Json -Depth 12|Set-Content -LiteralPath (Join-Path $folder 'Info.dat') -Encoding utf8NoBOM
    $map=@{version='3.3.0';colorNotes=@(@{b=2;x=0;y=0;c=0;d=1},@{b=4;x=3;y=0;c=1;d=1})}
    if($name -eq 'moved'){$map.colorNotes[1].b=6}
    if($name -eq 'chain-player'){
        $map.burstSliders=@(@{b=2;x=0;y=0;c=0;d=1;tb=3;tx=1;ty=1;sc=4;s=1})
        $map.customData=@{customEvents=@(@{b=0;t='AssignPlayerToTrack';d=@{track='player'}},
            @{b=0;t='AnimateTrack';d=@{track='player';offsetPosition=@(1,0,0)}})}
    }
    $mapFile=Join-Path $folder 'map.dat'
    if($name -ne 'missing'){$map|ConvertTo-Json -Depth 12|Set-Content -LiteralPath $mapFile -Encoding utf8NoBOM}
    $before=if(Test-Path -LiteralPath $mapFile){(Get-FileHash -LiteralPath $mapFile).Hash}else{$null}
    $request=Join-Path $folder 'request.json';$output=Join-Path $folder 'result.json'
    @{Folder=[IO.Path]::GetFullPath($folder);Characteristic='Standard';Difficulty='Expert';File='map.dat'}|ConvertTo-Json|Set-Content -LiteralPath $request -Encoding utf8NoBOM
    & dotnet $Binary $GameRoot --case-with-menu $request $output
    $code=$LASTEXITCODE;$report=Get-Content -LiteralPath $output -Raw|ConvertFrom-Json
    $reports[$name]=$report
    Assert-Report ($report.sourceContext.infoObservation -eq 'unchanged' -and $report.sourceContext.infoBeforeSha256 -match '^[A-F0-9]{64}$' -and $report.sourceContext.infoBeforeSha256 -eq $report.sourceContext.infoAfterSha256) "Info observations must be available independently of analysis status: $name"
    $expectedCode=if($name -in @('plain','moved')){0}elseif($name -eq 'missing'){4}else{3}
    Assert-Report ($code -eq $expectedCode) "Full analysis exit code changed: $name"
    $expectedMenu=if($name -in @('plain','moved')){'ready'}elseif($name -eq 'chain-player'){'partial'}elseif($name -eq 'missing'){'unavailable'}else{'unsupported'}
    Assert-Report ($report.menu.status -eq $expectedMenu) "Selective menu status is incorrect: $name"
    if($before){Assert-Report ((Get-FileHash -LiteralPath $mapFile).Hash -eq $before) "Report changed input: $name"}
}
$partial=$reports['chain-player']
Assert-Report ($partial.status -eq 'unsupported' -and $partial.menu.densityAvailable -and $partial.menu.independentDensity -and !$partial.menu.noteMetricsAvailable -and $null -eq $partial.menu.metrics -and $null -eq $partial.menu.median) 'A partial graph must not promote full geometry or expose fabricated metrics.'
Assert-Report ($partial.menu.squatsAvailable -and $partial.menu.squats -eq 0 -and $null -eq $partial.menu.squatError) 'A genuinely empty obstacle collection may expose zero without promoting unsupported notes.'
Assert-Report ($partial.menu.density.values.Count -eq 90 -and $partial.menu.history -eq 'not-read' -and $partial.menu.mapSha256.Length -eq 64) 'Partial report must preserve graph/source identity without reading history.'
Assert-Report ($reports['plain'].menu.density.values.Count -eq $reports['moved'].menu.density.values.Count -and $reports['plain'].menu.density.sha256 -ne $reports['moved'].menu.density.sha256) 'Changing graph values without changing segment count must change the density digest.'
Assert-Report (!$reports['plain'].PSObject.Properties['original'] -and $reports['plain'].validation.referenceComparison -eq 'not-performed') 'Menu snapshot must not overstate reference validation.'
$jumpFile=Join-Path $OutputDirectory 'normal-jump-settings.json'
@{policy=0;playerBeatOffset=0;fixedHalfJumpSeconds=0.5;standardSongMovement=$true}|ConvertTo-Json|Set-Content -LiteralPath $jumpFile -Encoding utf8NoBOM
$identity=& dotnet $Binary --jump-settings-identity $jumpFile
Assert-Report ($LASTEXITCODE -eq 0 -and $identity -eq 'normal:0:00000000:3F000000') 'Jump context preflight must report the validated identity.'
$invalidJump=Join-Path $OutputDirectory 'invalid-jump-settings.json'
'{"policy":0,"fixedHalfJumpSeconds":0}'|Set-Content -LiteralPath $invalidJump -Encoding utf8NoBOM
& dotnet $Binary --jump-settings-identity $invalidJump > (Join-Path $OutputDirectory 'invalid-jump.txt') 2>&1
Assert-Report ($LASTEXITCODE -eq 5) 'Invalid jump settings must fail preflight.'
$knownOutput=Join-Path $OutputDirectory 'known-jump-result.json'
$plainMap=Join-Path $OutputDirectory 'plain/map.dat';$plainBefore=(Get-FileHash -LiteralPath $plainMap).Hash
& dotnet $Binary $GameRoot --case-with-menu (Join-Path $OutputDirectory 'plain/request.json') $knownOutput $jumpFile
$knownCode=$LASTEXITCODE;$known=Get-Content -LiteralPath $knownOutput -Raw|ConvertFrom-Json
Assert-Report ($knownCode -eq 0 -and $known.menu.status -eq 'ready') 'Explicit menu jump context must preserve independent full-analysis status.'
Assert-Report ($known.menu.jumpSettings -eq 'normal:0:00000000:3F000000' -and $reports['plain'].menu.jumpSettings.StartsWith('not-supplied;')) 'Explicit context must reach the analyzer; default must remain unknown.'
Assert-Report ((Get-FileHash -LiteralPath $plainMap).Hash -eq $plainBefore) 'Jump context must not modify the map source.'
$unexpectedOutput=Join-Path $OutputDirectory 'unexpected-jump-result.json'
& dotnet $Binary $GameRoot --case (Join-Path $OutputDirectory 'plain/request.json') $unexpectedOutput $jumpFile > (Join-Path $OutputDirectory 'unexpected-jump.txt') 2>&1
Assert-Report ($LASTEXITCODE -eq 5 -and !(Test-Path -LiteralPath $unexpectedOutput)) 'Menu jump argument must not silently alter a full-analysis command.'
$legacyFolder=Join-Path $OutputDirectory 'legacy-timing'
New-Item -ItemType Directory -Path $legacyFolder|Out-Null
@{version='4.0.1';audio=@{bpm=120;songDuration=12};difficultyBeatmaps=@(@{characteristic='Standard';difficulty='Expert';beatmapDataFilename='map.dat'})}|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $legacyFolder 'Info.dat') -Encoding utf8NoBOM
'{"_version":"2.2.0","_notes":[{"_time":1,"_lineIndex":0,"_lineLayer":0,"_type":0,"_cutDirection":1},{"_time":4,"_lineIndex":3,"_lineLayer":0,"_type":1,"_cutDirection":1}],"_events":[{"_time":2,"_type":10,"_value":0,"_floatValue":0}],"_obstacles":[]}'|Set-Content -LiteralPath (Join-Path $legacyFolder 'map.dat') -Encoding utf8NoBOM
$legacyRequest=Join-Path $legacyFolder 'request.json'
@{Folder=[IO.Path]::GetFullPath($legacyFolder);Characteristic='Standard';Difficulty='Expert';File='map.dat'}|ConvertTo-Json|Set-Content -LiteralPath $legacyRequest -Encoding utf8NoBOM
$legacyBefore=(Get-FileHash -LiteralPath (Join-Path $legacyFolder 'map.dat')).Hash
foreach($context in @('native','custom','custom-jump')){
    $contextArgs=@();if($context -eq 'custom-jump'){$contextArgs+=@($jumpFile)}
    if($context -ne 'native'){$contextArgs+=@('--custom-v2-timing')}
    $legacyResult=Join-Path $legacyFolder ($context+'.json')
    & dotnet $Binary $GameRoot --case-with-menu $legacyRequest $legacyResult @contextArgs
    $legacyCode=$LASTEXITCODE;$legacy=Get-Content -LiteralPath $legacyResult -Raw|ConvertFrom-Json
    Assert-Report ($legacyCode -eq 3 -and $legacy.status -eq 'unsupported') 'Menu timing context must preserve native full-analysis refusal.'
    Assert-Report ($legacy.menu.noteMetricsAvailable -eq ($context -ne 'native')) 'Only explicit custom timing may accept type 10 as lighting.'
    $expectedTiming=if($context -eq 'native'){'NativeDefault'}else{'CustomSaveData'}
    Assert-Report ($legacy.menu.legacyTimingPolicy -eq $expectedTiming) 'Report must identify selected timing policy.'
}
Assert-Report ((Get-FileHash -LiteralPath (Join-Path $legacyFolder 'map.dat')).Hash -eq $legacyBefore) 'Timing context must preserve source bytes.'
$plainInfo=Join-Path $OutputDirectory 'plain/Info.dat'
$originalInfo=[IO.File]::ReadAllText($plainInfo)
try {
    $changedInfo=$originalInfo|ConvertFrom-Json
    $changedInfo.audio.bpm=121
    $changedInfo|ConvertTo-Json -Depth 12|Set-Content -LiteralPath $plainInfo -Encoding utf8NoBOM
    $changedOutput=Join-Path $OutputDirectory 'changed-info-result.json'
    & dotnet $Binary $GameRoot --case-with-menu (Join-Path $OutputDirectory 'plain/request.json') $changedOutput
    $changedCode=$LASTEXITCODE;$changed=Get-Content -LiteralPath $changedOutput -Raw|ConvertFrom-Json
    Assert-Report ($changedCode -eq 0 -and $changed.sourceContext.infoObservation -eq 'unchanged') 'A stable changed Info must retain the actual analysis status.'
    Assert-Report ($changed.mapSha256 -eq $reports['plain'].mapSha256 -and $changed.sourceContext.infoBeforeSha256 -ne $reports['plain'].sourceContext.infoBeforeSha256) 'Metadata edits must be distinguishable when the beatmap file is unchanged.'
    [IO.File]::WriteAllText($plainInfo,'{"broken":',[Text.UTF8Encoding]::new($false))
    $brokenOutput=Join-Path $OutputDirectory 'broken-info-result.json'
    & dotnet $Binary $GameRoot --case-with-menu (Join-Path $OutputDirectory 'plain/request.json') $brokenOutput
    $brokenCode=$LASTEXITCODE;$broken=Get-Content -LiteralPath $brokenOutput -Raw|ConvertFrom-Json
    Assert-Report ($brokenCode -eq 4 -and $broken.status -eq 'error' -and $broken.sourceContext.infoObservation -eq 'unavailable' -and $null -eq $broken.sourceContext.infoBeforeSha256 -and $null -eq $broken.sourceContext.infoAfterSha256) 'Unreadable Info observations must not replace the original analysis error.'
} finally { [IO.File]::WriteAllText($plainInfo,$originalInfo,[Text.UTF8Encoding]::new($false)) }
$invalidFolderRequest=Join-Path $OutputDirectory 'invalid-folder.request.json'
@{Folder='';Characteristic='Standard';Difficulty='Expert';File='map.dat'}|ConvertTo-Json|Set-Content -LiteralPath $invalidFolderRequest -Encoding utf8NoBOM
$invalidFolderOutput=Join-Path $OutputDirectory 'invalid-folder.result.json'
& dotnet $Binary $GameRoot --case-with-menu $invalidFolderRequest $invalidFolderOutput
$invalidFolderCode=$LASTEXITCODE;$invalidFolder=Get-Content -LiteralPath $invalidFolderOutput -Raw|ConvertFrom-Json
Assert-Report ($invalidFolderCode -eq 4 -and $invalidFolder.status -eq 'error' -and $invalidFolder.sourceContext.infoObservation -eq 'unavailable') 'Observation must preserve a structured analysis error for an invalid folder.'
$coverageInput=Join-Path $OutputDirectory 'coverage-input'
New-Item -ItemType Directory -Path $coverageInput|Out-Null
$caseIndex=0
foreach($name in @('plain','chain-player','unknown','missing')){
    Copy-Item -LiteralPath (Join-Path $OutputDirectory "$name/result.json") -Destination (Join-Path $coverageInput ('{0:D3}.result.json' -f $caseIndex))
    $caseIndex++
}
$coverageOutput=Join-Path $OutputDirectory 'coverage.json'
$coverageSummary=Join-Path $OutputDirectory 'coverage-summary.json'
& dotnet $Binary --check-noodle-menu-coverage $coverageInput $coverageOutput $coverageSummary
if($LASTEXITCODE){throw 'Synthetic coverage report failed.'}
$coverage=Get-Content -LiteralPath $coverageSummary -Raw|ConvertFrom-Json
Assert-Report ($coverage.cases -eq 4 -and $coverage.statuses.ready -eq 1 -and $coverage.statuses.partial -eq 1 -and $coverage.statuses.unsupported -eq 1 -and $coverage.statuses.unavailable -eq 1) 'Coverage statuses must distinguish partial data, unsupported format and missing input.'
Assert-Report ($coverage.availability.noteMetrics -eq 1 -and $coverage.availability.squats -eq 2 -and $coverage.availability.density -eq 2 -and $coverage.availability.independentDensity -eq 1) 'Missing/unsupported cases must not be counted as available metrics.'
Assert-Report ($coverage.limitations.noteError.Count -eq 1 -and $coverage.limitations.noteError[0].cases -eq 1 -and $coverage.limitations.squatError.Count -eq 0 -and $coverage.limitations.densityError.Count -eq 0) 'Partial-result limitation groups must retain their independent metric scope.'
Assert-Report ($coverage.unavailableSources.Count -eq 1 -and $coverage.unavailableSources[0] -eq '003.result.json') 'Coverage must identify the missing source explicitly.'
@{checks=$checks;status='pass';scope='bounded synthetic report cases; full-analysis status and selective menu status remain separate; no user history or game process'}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $OutputDirectory 'checks.json') -Encoding utf8NoBOM
Write-Host "Passed $checks menu report checks."
