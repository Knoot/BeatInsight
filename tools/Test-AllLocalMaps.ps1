#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$MapsRoot,
    [string]$GameRoot,
    [string]$Manifest,
    [string]$OutputDirectory,
    [ValidateRange(5,3600)][int]$TimeoutSeconds = 120,
    [string]$MenuJumpSettingsFile,
    [switch]$CustomV2Timing
)
$ErrorActionPreference = 'Stop'
$workspace = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'LocalSettings.ps1')
$previousArtifactRoot=$env:BEATINSIGHT_LOCAL_ROOT
try {
$env:BEATINSIGHT_LOCAL_ROOT=Get-BeatInsightLocalRoot
. (Join-Path $PSScriptRoot 'MapInventory.ps1')
$GameRoot = Get-BeatInsightSetting 'GameRoot' $GameRoot
$MapsRoot = Get-BeatInsightSetting 'MapsRoot' $MapsRoot $GameRoot
$MapsRoot = (Resolve-Path -LiteralPath $MapsRoot).Path
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path
if (!$OutputDirectory) { $OutputDirectory = Join-Path (Get-BeatInsightLocalRoot) ('runs/' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$OutputDirectory=Resolve-BeatInsightOutputDirectory $OutputDirectory
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Choose a new OutputDirectory; existing results will not be overwritten.' }
$project = Join-Path $workspace 'tools/BeatInsight.Compare/BeatInsight.Compare.csproj'
$cache = Get-BeatInsightSetting 'NuGetPackageRoot'
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
$buildArtifacts=New-BeatInsightBuildPath 'all-local-maps' (Join-Path $OutputDirectory '.build')
& dotnet restore $project --artifacts-path $buildArtifacts --source $cache -p:NuGetAudit=false "-p:GameRoot=$GameRoot"
if ($LASTEXITCODE) { throw 'Restore failed. Populate the local package cache first.' }
& dotnet build $project --artifacts-path $buildArtifacts --no-restore -c Release --verbosity quiet "-p:GameRoot=$GameRoot"
if ($LASTEXITCODE) { throw 'Comparison build failed.' }
$binary = Join-Path $buildArtifacts 'bin/BeatInsight.Compare/release/BeatInsight.Compare.dll'
$profileVersion=[int](& dotnet $binary --profile-version)
if($LASTEXITCODE){throw 'Failed to read analysis profile version.'}
$menuJumpSnapshot=$null;$menuJumpIdentity=$null
if($MenuJumpSettingsFile){
    $menuJumpSnapshot=Join-Path $OutputDirectory 'menu-jump-settings.json'
    Copy-Item -LiteralPath (Resolve-Path -LiteralPath $MenuJumpSettingsFile).Path -Destination $menuJumpSnapshot
    $menuJumpIdentity=& dotnet $binary --jump-settings-identity $menuJumpSnapshot
    if($LASTEXITCODE){throw 'Invalid menu jump settings; bulk comparison was not started.'}
    $menuJumpIdentity=[string]$menuJumpIdentity
}
& dotnet $binary $GameRoot --self-test
if ($LASTEXITCODE) { throw 'Oracle self-test failed; bulk comparison was not started.' }
$caseDirectory = Join-Path $OutputDirectory 'cases'
New-Item -ItemType Directory -Path $caseDirectory | Out-Null
function Read-Cases([string]$folder) {
    $infoFile = Get-ChildItem -LiteralPath $folder -File -Filter 'info.dat' | Select-Object -First 1
    if (!$infoFile) { throw "Missing Info.dat: $folder" }
    $info = Get-Content -LiteralPath $infoFile.FullName -Raw | ConvertFrom-Json
    if ($info._difficultyBeatmapSets) {
        foreach ($set in $info._difficultyBeatmapSets) {
            foreach ($d in $set._difficultyBeatmaps) {
                [ordered]@{Folder=$folder;Characteristic=$set._beatmapCharacteristicName;Difficulty=$d._difficulty;File=$d._beatmapFilename}
            }
        }
    } else {
        foreach ($d in $info.difficultyBeatmaps) {
            [ordered]@{Folder=$folder;Characteristic=$d.characteristic;Difficulty=$d.difficulty;File=$d.beatmapDataFilename}
        }
    }
}
$cases = [Collections.Generic.List[object]]::new()
$inventoryErrors = [Collections.Generic.List[object]]::new()
$inventorySkipped = [Collections.Generic.List[object]]::new()
$inventoryWarnings = [Collections.Generic.List[object]]::new()
$inventoriedFolders=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
function Read-InventoryCases([string]$folder){
    $declared=@(Read-Cases $folder)
    if($inventoriedFolders.Add([IO.Path]::GetFullPath($folder))){
        foreach($warning in Get-BeatInsightDuplicateMapDeclarations $declared){
            $inventoryWarnings.Add($warning)
            Write-Warning ("Repeated Info declaration: {0}/{1}/{2}/{3} ({4} declarations)" -f (Split-Path $folder -Leaf),$warning.characteristic,$warning.difficulty,$warning.file,$warning.occurrences)
        }
    }
    $declared
}
if ($Manifest) {
    $selection = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json
    foreach ($selected in $selection.maps) {
        $folder = Join-Path $MapsRoot $selected.Folder
        $match = @(Read-InventoryCases $folder | Where-Object { $_.Characteristic -ceq $selected.Characteristic -and $_.Difficulty -ceq $selected.Difficulty -and (!$selected.File -or $_.File -ceq $selected.File) })
        $distinctFiles=@($match | ForEach-Object {[IO.Path]::GetFullPath((Join-Path $_.Folder $_.File))} | Sort-Object -Unique)
        if ($distinctFiles.Count -ne 1) { throw "Manifest selection is missing or ambiguous; specify File: $($selected.Folder)" }
        $cases.Add($match[0])
    }
} else {
    foreach ($info in Get-BeatInsightMapInfoFiles $MapsRoot $inventorySkipped | Sort-Object FullName) {
        try { foreach ($case in Read-InventoryCases $info.DirectoryName) { $cases.Add($case) } }
        catch { $inventoryErrors.Add(@{folder=$info.DirectoryName;error=$_.Exception.Message}) }
    }
}
if (!$cases.Count) { throw 'No beatmaps discovered.' }
$code = @(Get-ChildItem (Join-Path $workspace 'src'),(Join-Path $workspace 'tools') -Recurse -File | Where-Object { $_.Extension -in '.cs','.csproj','.ps1' -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } | Sort-Object FullName | ForEach-Object { @{file=[IO.Path]::GetRelativePath($workspace,$_.FullName);sha256=(Get-FileHash -LiteralPath $_.FullName).Hash} })
$referenceFiles=@('Analysis','Preview')|ForEach-Object {Get-BeatInsightReferenceAssembly $_ $GameRoot}
$dependencies = @($referenceFiles)+@('BeatmapCore.dll','DataModels.dll','UnityEngine.CoreModule.dll'|ForEach-Object {Join-Path $GameRoot ('Beat Saber_Data/Managed/'+$_)}) | ForEach-Object { @{file=[IO.Path]::GetRelativePath($GameRoot,$_);sha256=(Get-FileHash -LiteralPath $_).Hash} }
$run = [ordered]@{schemaVersion=3;profileVersion=$profileVersion;startedUtc=[DateTime]::UtcNow.ToString('o');gameRoot=$GameRoot;mapsRoot=$MapsRoot;selection=$Manifest;expectedCases=$cases.Count;timeoutSeconds=$TimeoutSeconds;code=$code;dependencies=$dependencies;binarySha256=(Get-FileHash -LiteralPath $binary).Hash;inventoryErrors=$inventoryErrors.ToArray();inventorySkipped=$inventorySkipped.ToArray();inventoryWarnings=$inventoryWarnings.ToArray();inventoryPolicy='stop-at-level-root';coverage='neutral modifiers; supported extension data adapters; gameplay objects only; per-hand input order; synthetic history positions and last-100 selection; event capture not compared';cases=$cases.ToArray()}
$run['menuCoverage']='separate selective snapshot and density values/digest; no history; full-analysis status unchanged'
$run['menuLegacyTimingPolicy']=if($CustomV2Timing){'CustomSaveData'}else{'NativeDefault'}
$run['menuJumpSettings']=if($menuJumpSnapshot){@{provided=$true;identity=$menuJumpIdentity;file='menu-jump-settings.json';sha256=(Get-FileHash -LiteralPath $menuJumpSnapshot).Hash}}else{@{provided=$false;identity='unknown'}}
$run | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'run.json') -Encoding utf8NoBOM
$counts = [ordered]@{pass=0;analyzed=0;mismatch=0;unsupported=0;error=0;timeout=0;crash=0}
$menuCounts = [ordered]@{ready=0;partial=0;unsupported=0;unavailable=0;error=0;notReported=0}
$ledgerPath = Join-Path $OutputDirectory 'results.jsonl'
$ledger = [IO.StreamWriter]::new($ledgerPath,$false,[Text.UTF8Encoding]::new($false))
$ledger.AutoFlush = $true
try {
    for ($index=0;$index -lt $cases.Count;$index++) {
        $id = '{0:D6}' -f $index
        $requestPath = Join-Path $caseDirectory ($id + '.request.json')
        $resultPath = Join-Path $caseDirectory ($id + '.json')
        $cases[$index] | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $requestPath -Encoding utf8NoBOM
        $start = [Diagnostics.ProcessStartInfo]::new((Get-Command dotnet).Source)
        $start.UseShellExecute=$false; $start.CreateNoWindow=$true
        $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
        foreach ($argument in @($binary,$GameRoot,'--case-with-menu',$requestPath,$resultPath)) { $start.ArgumentList.Add($argument) }
        if($menuJumpSnapshot){$start.ArgumentList.Add($menuJumpSnapshot)}
        if($CustomV2Timing){$start.ArgumentList.Add('--custom-v2-timing')}
        $process = [Diagnostics.Process]::new();$process.StartInfo=$start
        $timer = [Diagnostics.Stopwatch]::StartNew()
        try {
            $null=$process.Start()
            $stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
            if (!$process.WaitForExit($TimeoutSeconds*1000)) {
                $process.Kill($true);$process.WaitForExit()
                $record=@{schemaVersion=3;profileVersion=$profileVersion;status='timeout';request=$cases[$index];error="Exceeded $TimeoutSeconds seconds"}
            } elseif (Test-Path -LiteralPath $resultPath) {
                $record=Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json -AsHashtable
                $expectedExit=@{pass=0;analyzed=0;mismatch=2;unsupported=3;error=4}[$record.status]
                if ($null -eq $expectedExit -or $expectedExit -ne $process.ExitCode) { throw 'Child exit code disagrees with result status.' }
            } else {
                $record=@{schemaVersion=3;profileVersion=$profileVersion;status='crash';request=$cases[$index];exitCode=$process.ExitCode;error=$stderr.GetAwaiter().GetResult()}
            }
            $err=$stderr.GetAwaiter().GetResult()
            if ($err) { [IO.File]::WriteAllText((Join-Path $caseDirectory ($id+'.stderr.txt')),$err) }
            $null=$stdout.GetAwaiter().GetResult()
        } catch { $record=@{schemaVersion=3;profileVersion=$profileVersion;status='crash';request=$cases[$index];error=$_.Exception.ToString()} }
        finally {
            try { if (!$process.HasExited) { $process.Kill($true);$process.WaitForExit() } } catch { }
            $process.Dispose()
        }
        $record['caseId']=$id;$record['elapsedSeconds']=$timer.Elapsed.TotalSeconds
        $record | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $resultPath -Encoding utf8NoBOM
        $counts[$record.status]++
        [string]$menuStatus=if($record.menu){$record.menu.status}else{'notReported'}
        if(!$menuCounts.Contains($menuStatus)){$menuStatus='error'}
        $menuCounts[$menuStatus]++
        $ledger.WriteLine(($record | ConvertTo-Json -Depth 20 -Compress))
        $summary=@{schemaVersion=3;profileVersion=$profileVersion;complete=$false;processed=$index+1;expected=$cases.Count;counts=$counts;menuCounts=$menuCounts;inventoryErrors=$inventoryErrors.Count;inventorySkipped=$inventorySkipped.Count;inventoryWarnings=$inventoryWarnings.Count;allCasesCompared=($counts.analyzed -eq 0 -and $counts.unsupported -eq 0 -and $counts.error -eq 0 -and $counts.timeout -eq 0 -and $counts.crash -eq 0 -and $inventoryErrors.Count -eq 0);updatedUtc=[DateTime]::UtcNow.ToString('o')}
        $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'summary.json') -Encoding utf8NoBOM
        Write-Host ('[{0}/{1}] {2}: {3} {4}/{5}' -f ($index+1),$cases.Count,$record.status,(Split-Path $cases[$index].Folder -Leaf),$cases[$index].Characteristic,$cases[$index].Difficulty)
    }
    $summary.complete=$true
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'summary.json') -Encoding utf8NoBOM
} finally { $ledger.Dispose() }
Write-Host "Results: $OutputDirectory"
$counts | Format-Table -AutoSize
Write-Host 'Selective menu analysis:'
$menuCounts | Format-Table -AutoSize
if ($counts.mismatch -or $counts.error -or $counts.timeout -or $counts.crash -or $inventoryErrors.Count -or $menuCounts.error) { exit 2 }
if ($counts.unsupported) { exit 3 }

} finally { $env:BEATINSIGHT_LOCAL_ROOT=$previousArtifactRoot }
