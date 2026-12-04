using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BeatInsight.Core;
using BeatInsight.Formats;
using IPA.Utilities.Async;

namespace BeatInsight.Mod;

internal static class GameMapDocuments
{
    // Allow a second captured request to join an in-flight analysis.
    static readonly SemaphoreSlim DocumentSlots = new SemaphoreSlim(2);
    static readonly SemaphoreSlim CaptureSlot = new SemaphoreSlim(1);
    static readonly SharedMapAnalysisCache AnalysisCache = new SharedMapAnalysisCache();

    internal static void ClearCache()=>AnalysisCache.Clear();

    internal static async Task<SelectedMapAnalysis> AnalyzeAsync(
        MenuSelection selection, CancellationToken token, int segmentCount = 0)
    {
        await DocumentSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SelectedMapRequest request;
            await CaptureSlot.WaitAsync(token).ConfigureAwait(false);
            try
            {
                request=await CaptureAsync(selection,token,menuDiagnostics:segmentCount==0,
                    requireDuration:segmentCount!=0).ConfigureAwait(false);
            }
            finally {CaptureSlot.Release();}
            if ((selection.Features & AnalysisFeatures.OwnDeaths) != 0)
                await WaitForHistoryAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await AnalysisCache.AnalyzeAsync(request,segmentCount,token).ConfigureAwait(false);
        }
        finally {DocumentSlots.Release();}
    }

    static async Task WaitForHistoryAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pending=RuntimeCapture.PendingHistoryWrites();
        if(!pending.IsCompleted&&token.CanBeCanceled)
        {
            var canceled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration=token.Register(()=>canceled.TrySetResult(true));
            await Task.WhenAny(pending,canceled.Task).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        await pending.ConfigureAwait(false);
    }

    static async Task<SelectedMapRequest> CaptureAsync(MenuSelection selection, CancellationToken token, bool menuDiagnostics = false, bool requireDuration = false)
    {
        var result=await UnityMainThreadTaskScheduler.Factory.StartNew(()=> {
            token.ThrowIfCancellationRequested();
            return selection.Model.LoadBeatmapLevelDataAsync(selection.LevelId,BeatmapLevelDataVersion.Original,token);
        }).Unwrap().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await UnityMainThreadTaskScheduler.Factory.StartNew(()=> {
            token.ThrowIfCancellationRequested();
            if(result.isError||result.beatmapLevelData==null)throw new IOException("Game loader could not load the selected level");
            string? userData=(selection.Features & (AnalysisFeatures.ImportedDeaths | AnalysisFeatures.OwnDeaths))!=0
                ? IPA.Utilities.UnityGame.UserDataPath : null;
            if(menuDiagnostics)RuntimeDiagnostics.Record("menu.source",new{provider=result.beatmapLevelData.GetType().FullName,selection.LevelId,
                    selection.Characteristic,selection.Difficulty,features=selection.Features.ToString(),timing=selection.TimingPolicy.ToString()});
            if(result.beatmapLevelData is BeatmapLevelDataSO bundled&&!selection.LevelId.StartsWith("custom_level_",StringComparison.OrdinalIgnoreCase))
            {
                var level=selection.Model.GetBeatmapLevel(selection.LevelId)??throw new FileNotFoundException("Selected level metadata is unavailable");
                if(level.songTimeOffset!=0)throw new NotSupportedException("Bundled map audio offsets have not been validated");
                var key=selection.Key;
                string json=result.beatmapLevelData.GetBeatmapString(in key)??throw new FileNotFoundException("Selected bundled beatmap data is unavailable");
                string? audio=result.beatmapLevelData.GetAudioDataString();
                bool needDuration=requireDuration||(selection.Features&(AnalysisFeatures.Density|AnalysisFeatures.ImportedDeaths|AnalysisFeatures.OwnDeaths|AnalysisFeatures.Reference))!=0;
                float duration=needDuration?(bundled.songAudioClip!=null?bundled.songAudioClip.length:level.songDuration):0;
                var documents=MapDocuments.Bundled(json,audio,level.beatsPerMinute,duration,selection.Characteristic,selection.Difficulty);
                if(needDuration)documents=new MapDocuments(documents.InfoJson,documents.BeatmapJson,documents.AudioJson,documents.File,duration);
                if(menuDiagnostics)RuntimeDiagnostics.Record("menu.documents",new{source="bundle",selection.LevelId,
                    selection.Characteristic,selection.Difficulty,characters=json.Length,audioCharacters=audio?.Length,bpm=level.beatsPerMinute,duration});
                return new SelectedMapRequest(selection.LevelId,selection.Characteristic,selection.Difficulty,selection.DifficultyRank,"",
                    userData==null?null:Path.Combine(userData,"SongPlayData.json"),userData==null?null:Path.Combine(userData,DeathHistoryStore.FileName),features:selection.Features,
                    jumpSettings:selection.JumpSettings,preserveExtendedWallLayers:selection.PreserveExtendedWallLayers,documents:documents,timingPolicy:selection.TimingPolicy);
            }
            if(!(result.beatmapLevelData is FileSystemBeatmapLevelData))
                throw new NotSupportedException("This beatmap data provider is not supported by BeatInsight");
            var selectedKey=selection.Key;
            string info=CachedCustomInfo.Read(selection.Model,selection.LevelId);
            string beatmap=result.beatmapLevelData.GetBeatmapString(in selectedKey)??throw new FileNotFoundException("Selected custom beatmap data is unavailable");
            string? customAudio=result.beatmapLevelData.GetAudioDataString();
            bool customDuration=requireDuration||(selection.Features&(AnalysisFeatures.Density|AnalysisFeatures.ImportedDeaths|AnalysisFeatures.OwnDeaths|AnalysisFeatures.Reference))!=0;
            float? length=customDuration?(selection.Model.GetBeatmapLevel(selection.LevelId)??throw new FileNotFoundException("Selected custom level metadata is unavailable")).songDuration:null;
            var customDocuments=MapDocuments.Custom(info,beatmap,customAudio,length);
            if(menuDiagnostics)RuntimeDiagnostics.Record("menu.documents",new{source="custom-cache",selection.LevelId,selection.Characteristic,selection.Difficulty,
                characters=beatmap.Length,infoCharacters=info.Length,audioCharacters=customAudio?.Length,duration=length});
            return new SelectedMapRequest(selection.LevelId,selection.Characteristic,selection.Difficulty,selection.DifficultyRank,"",
                userData==null?null:Path.Combine(userData,"SongPlayData.json"),userData==null?null:Path.Combine(userData,DeathHistoryStore.FileName),features:selection.Features,jumpSettings:selection.JumpSettings,
                preserveExtendedWallLayers:selection.PreserveExtendedWallLayers,documents:customDocuments,timingPolicy:selection.TimingPolicy);
        }).ConfigureAwait(false);
    }
}
