#requires -Version 7.0
param([string]$OutputDirectory)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'LocalSettings.ps1')
if(!$OutputDirectory){$OutputDirectory=Join-Path (Get-BeatInsightLocalRoot) ('playlist-checks/'+[Guid]::NewGuid().ToString('N'))}
if(Test-Path -LiteralPath $OutputDirectory){throw 'Choose a new fixture directory.'}
New-Item -ItemType Directory -Path $OutputDirectory|Out-Null
$manifestPath=Join-Path $OutputDirectory 'tasks.json'
$playlistPath=Join-Path $OutputDirectory 'BeatInsight.bplist'
$manifest=@{playlistTitle='BeatInsight';instructions='Synthetic checks';tasks=@(
    @{id='first';hash=('1'*40);songName='First';levelAuthorName='Fixture';characteristic='Standard';difficulty='Easy';instructions='First check'},
    @{id='second';hash=('2'*40);songName='Second';levelAuthorName='Fixture';characteristic='Standard';difficulty='Expert';instructions='Second check'},
    @{id='first-v1441';gameVersion='1.44.1';hash=('1'*40);songName='First';levelAuthorName='Fixture';characteristic='Standard';difficulty='Easy';instructions='Another game target'})}
function Sync {
    ConvertTo-Json -InputObject $manifest -Depth 20|Set-Content -LiteralPath $manifestPath
    & (Join-Path $PSScriptRoot 'Sync-TestPlaylist.ps1') -ManifestPath $manifestPath -PlaylistPath $playlistPath|Out-Null
    return Get-Content -LiteralPath $playlistPath -Raw|ConvertFrom-Json -AsHashtable
}
$checks=0
function Check([bool]$ok,[string]$message){if(!$ok){throw $message};$script:checks++}
$playlist=Sync
Check ($playlist.songs.Count -eq 2) 'Initial queue missing songs'
Check (@($playlist.songs|Where-Object songName -eq 'First')[0].difficulties.Count -eq 1) 'Multiple game targets must not duplicate the same difficulty'
Check ($playlist.playlistDescription.Contains('Beat Saber 1.44.1: First')) 'Game target missing from queue instructions'
$text=[IO.File]::ReadAllText($playlistPath)
$playlist=Sync
Check ($text -eq [IO.File]::ReadAllText($playlistPath)) 'Second sync is not idempotent'
$playlist.image='retained image'
$playlist.playlistAuthor='fixture author'
$playlist.playlistDescription+="`n`nUser notes"
$playlist.customData.unrelated='retained field'
$manual=@{hash=('A'*40);songName='Manual';difficulties=@(@{characteristic='Standard';name='Expert'})}
$playlist.songs+=@($manual)
ConvertTo-Json -InputObject $playlist -Depth 40|Set-Content -LiteralPath $playlistPath
$manifest.tasks=@($manifest.tasks|Select-Object -First 1)
$playlist=Sync
Check ($playlist.songs.Count -eq 2 -and @($playlist.songs|Where-Object songName -eq 'Manual').Count -eq 1) 'Retired task/manual song handling failed'
Check ($playlist.image -eq 'retained image' -and $playlist.playlistAuthor -eq 'fixture author' -and $playlist.customData.unrelated -eq 'retained field') 'User metadata changed'
Check ($playlist.playlistDescription.EndsWith('User notes') -and !$playlist.playlistDescription.Contains('Second')) 'Description did not retire task or preserve notes'
($playlist.songs|Where-Object hash -eq $manifest.tasks[0].hash).songName='User edited queued song'
ConvertTo-Json -InputObject $playlist -Depth 40|Set-Content -LiteralPath $playlistPath
$manifest.tasks=@()
$playlist=Sync
Check ($playlist.songs.Count -eq 2) 'Edited queued song was removed'
$before=[IO.File]::ReadAllText($playlistPath)
$manifest.tasks=@(@{id='bad';hash='invalid'})
try{$null=Sync;throw 'Invalid task accepted'}catch{if($_.Exception.Message -ne 'Invalid or duplicate runtime playlist task.'){throw}}
Check ($before -eq [IO.File]::ReadAllText($playlistPath)) 'Invalid task modified playlist'
$result=@{checks=$checks;failed=0;scope='Synthetic playlist merge, ownership, retirement, idempotence and preservation; no game playlist modified'}
$result|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $OutputDirectory 'result.json')
$result|ConvertTo-Json
