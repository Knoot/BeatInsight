#requires -Version 7.0
[CmdletBinding()]
param([string]$GameRoot,[string]$PlaylistPath,[string]$ManifestPath)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'LocalSettings.ps1')
if(!$ManifestPath){$ManifestPath=Join-Path (Split-Path $PSScriptRoot -Parent) 'tests/runtime-playlist.json'}
if(!$PlaylistPath){$PlaylistPath=Join-Path (Get-BeatInsightSetting GameRoot $GameRoot) 'Playlists/BeatInsight.bplist'}
$manifest=Get-Content -LiteralPath $ManifestPath -Raw|ConvertFrom-Json -AsHashtable
if($manifest.playlistTitle -ne 'BeatInsight' -or $manifest.instructions -isnot [string] -or $manifest.tasks -isnot [array]){throw 'Invalid development playlist manifest.'}
$ids=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach($task in $manifest.tasks){
    if(!$task.id -or !$ids.Add($task.id) -or $task.hash -notmatch '^[A-Fa-f0-9]{40}$' -or
       !$task.songName -or !$task.characteristic -or $task.difficulty -notin @('Easy','Normal','Hard','Expert','ExpertPlus') -or !$task.instructions){throw 'Invalid or duplicate runtime playlist task.'}
}
$exists=Test-Path -LiteralPath $PlaylistPath
$playlist=if($exists){Get-Content -LiteralPath $PlaylistPath -Raw|ConvertFrom-Json -AsHashtable}else{@{playlistTitle='BeatInsight';playlistAuthor='';playlistDescription='';songs=@();image=''}}
if($playlist.songs -isnot [array]){throw 'Playlist songs must be an array.'}
if($playlist.ContainsKey('customData') -and $playlist.customData -isnot [Collections.IDictionary]){throw 'Unsupported playlist customData.'}
if(!$playlist.ContainsKey('customData')){$playlist.customData=@{}}
$state=$playlist.customData.beatInsightTestQueue
if($state -and $state -isnot [Collections.IDictionary]){throw 'Unsupported playlist queue state.'}
# Remove only previously owned entries, and only if they have not been edited.
# All other songs, difficulty selections and custom fields are retained.
$songs=[Collections.Generic.List[object]]::new()
foreach($song in $playlist.songs){
    $owned=@($state.songs|Where-Object {$_.hash -eq $song.hash -and
        (ConvertTo-Json -InputObject $_.entry -Depth 30 -Compress) -eq (ConvertTo-Json -InputObject $song -Depth 30 -Compress)})
    if(!$owned.Count){$songs.Add($song)}
}
$ownedSongs=[Collections.Generic.List[object]]::new()
foreach($group in ($manifest.tasks|Group-Object hash)){
    $task=$group.Group[0]
    $existing=@($songs|Where-Object hash -eq $task.hash)
    if($existing.Count -gt 1){throw 'Ambiguous duplicate song hash in playlist.'}
    if($existing.Count){
        $song=$existing[0]
        foreach($item in $group.Group){
            if(!@($song.difficulties|Where-Object {$_.characteristic -eq $item.characteristic -and $_.name -eq $item.difficulty}).Count){
                # An absent/empty difficulty list means all difficulties; keep it.
                if($song.difficulties.Count){$song.difficulties+=@(@{characteristic=$item.characteristic;name=$item.difficulty})}
            }
        }
    }else{
        $entry=[ordered]@{songName=$task.songName;levelAuthorName=$task.levelAuthorName;hash=$task.hash.ToUpperInvariant();levelid='custom_level_'+$task.hash.ToUpperInvariant();difficulties=@($group.Group|Select-Object characteristic,difficulty -Unique|ForEach-Object {@{characteristic=$_.characteristic;name=$_.difficulty}})}
        if($task.key){$entry.key=$task.key}
        $songs.Add($entry);$ownedSongs.Add(@{hash=$entry.hash;entry=$entry})
    }
}
$generated=$manifest.instructions+"`n`n"+(($manifest.tasks|ForEach-Object {
    $target=if($_.gameVersion){"Beat Saber $($_.gameVersion): "}else{''}
    "$target$($_.songName) — $($_.characteristic) / $($_.difficulty)`n$($_.instructions)"
})-join "`n`n")
$description=[string]$playlist.playlistDescription
if($state.generatedDescription){$description=$description.Replace([string]$state.generatedDescription,'').Trim()}
elseif($description -eq $generated){$description=''}
$playlist.playlistTitle=$manifest.playlistTitle
$playlist.playlistDescription=$generated+$(if($description){"`n`n"+$description}else{''})
$playlist.songs=$songs.ToArray()
$playlist.customData.beatInsightTestQueue=@{schemaVersion=1;generatedDescription=$generated;songs=$ownedSongs.ToArray();tasks=@($manifest.tasks|ForEach-Object {$_.id})}
$json=ConvertTo-Json -InputObject $playlist -Depth 40
$null=$json|ConvertFrom-Json
if($exists){
    $backup=Join-Path (Get-BeatInsightLocalRoot) ('playlist-backups/'+(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
    New-Item -ItemType Directory -Path $backup -Force|Out-Null
    Copy-Item -LiteralPath $PlaylistPath -Destination (Join-Path $backup 'BeatInsight.bplist')
}
$target=[IO.Path]::GetFullPath($PlaylistPath)
$temporary=Join-Path (Split-Path $target -Parent) ('.'+[IO.Path]::GetFileName($target)+'.'+[Guid]::NewGuid().ToString('N')+'.tmp')
try {
    [IO.File]::WriteAllText($temporary,$json,[Text.UTF8Encoding]::new($false))
    # Replace a completed file in the same directory. A failed serialization or
    # write must not truncate the existing development queue.
    if($exists){[IO.File]::Replace($temporary,$target,[NullString]::Value)}
    else{[IO.File]::Move($temporary,$target)}
} finally {
    if(Test-Path -LiteralPath $temporary){Remove-Item -LiteralPath $temporary}
}
Write-Output "BeatInsight playlist synchronized: $($manifest.tasks.Count) tasks, $($songs.Count) songs."
