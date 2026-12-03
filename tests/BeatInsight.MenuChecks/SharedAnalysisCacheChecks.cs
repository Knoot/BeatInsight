using System.Reflection;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class SharedAnalysisCacheChecks
{
    internal static async Task Run(Action<bool,string> check,string scratch)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"expert.dat"}]}""";
        const string map="""{"version":"3.3.0","colorNotes":[{"b":2,"c":0,"d":1},{"b":4,"c":1,"d":0}]}""";
        var cache=new SharedMapAnalysisCache();
        long Computations()=>(long)typeof(SharedMapAnalysisCache).GetProperty("Computations",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(cache)!;
        var folder=Path.Combine(scratch,"shared-analysis");
        Directory.CreateDirectory(folder);
        var own=Path.Combine(folder,DeathHistoryStore.FileName);
        var legacy=Path.Combine(folder,"SongPlayData.json");
        const string levelId="cache-test";
        var mapKey=PlayHistory.Key(levelId,3,"Standard");
        SelectedMapRequest Request(AnalysisFeatures features,string json=map,float duration=12,string level=levelId)
            =>new(level,"Standard","Expert",3,"",legacy,own,features:features,documents:MapDocuments.Custom(info,json,null,duration));

        var full=Request(new MenuVisibility().Features);
        var first=await cache.AnalyzeAsync(full,0,default);
        check(JToken.DeepEquals(JToken.FromObject(first),JToken.FromObject(SelectedMapAnalyzer.Load(full))),
            "Cached menu snapshot equals the original calculation with missing histories");
        first.Corrected.Segments[0]=999;
        first.FirstLeftNote!.Time=999;

        DeathHistoryStore.Append(own,new DeathRecord {Id="new-cache-death",MapKey=mapKey,SongTimeSeconds=3,Date=10});
        File.WriteAllText(legacy,"{\""+mapKey+"\":[{\"LastNote\":1,\"Date\":11}]}");
        var refreshed=await cache.AnalyzeAsync(full,0,default);
        check(Computations()==1&&refreshed.DeathMarkers.Length==2&&refreshed.Corrected.Segments[0]!=999&&refreshed.FirstLeftNote!.Time!=999,
            "History updates and output mutation do not invalidate or corrupt static analysis");
        check(JToken.DeepEquals(JToken.FromObject(refreshed),JToken.FromObject(SelectedMapAnalyzer.Load(full))),
            "Rehydrated histories preserve menu status and marker semantics");

        var density=Request(AnalysisFeatures.Density);
        var api=await cache.AnalyzeAsync(density,90,default);
        check(Computations()==1&&JToken.DeepEquals(JToken.FromObject(api),JToken.FromObject(await SelectedMapAnalyzer.LoadSegmentedAsync(density,90,default))),
            "Ordinary menu calculation supplies the equivalent 90-segment API snapshot");

        await cache.AnalyzeAsync(density,180,default);
        var changed=await cache.AnalyzeAsync(Request(AnalysisFeatures.Density,map.Replace("\"b\":4","\"b\":8")),90,default);
        var longer=await cache.AnalyzeAsync(Request(AnalysisFeatures.Density,duration:20),90,default);
        check(Computations()==4&&!changed.Corrected.Segments.SequenceEqual(api.Corrected.Segments)&&longer.Duration==20,
            "Resolution, changed beatmap and changed duration get distinct results");

        var changedInfo=info.Replace("\"bpm\":120","\"bpm\":60");
        var metadataRequest=new SelectedMapRequest(levelId,"Standard","Expert",3,"",features:AnalysisFeatures.Density,
            documents:MapDocuments.Custom(changedInfo,map,null,12));
        var retimed=await cache.AnalyzeAsync(metadataRequest,90,default);
        check(Computations()==5&&!retimed.Corrected.Segments.SequenceEqual(api.Corrected.Segments),
            "Info metadata changes invalidate the density result even with the same beatmap bytes");

        cache.Clear();
        using var canceled=new CancellationTokenSource();
        var worker=(SemaphoreSlim)typeof(SharedMapAnalysisCache).GetField("worker",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(cache)!;
        var joins=typeof(SharedMapAnalysisCache).GetProperty("Joins",BindingFlags.Instance|BindingFlags.NonPublic)!;
        Task<SelectedMapAnalysis> surviving;
        await worker.WaitAsync();
        try
        {
            var leaving=cache.AnalyzeAsync(density,90,canceled.Token);
            surviving=cache.AnalyzeAsync(density,90,default);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while((long)joins.GetValue(cache)! == 0)await Task.Delay(1,deadline.Token);
            canceled.Cancel();
            try {await leaving.WaitAsync(TimeSpan.FromSeconds(10));}catch(OperationCanceledException) when(canceled.IsCancellationRequested){}
            check(leaving.IsCanceled&&!surviving.IsCompleted,"Canceling one joined client releases its wait while another remains queued");
        }
        finally {worker.Release();}
        var survivor=await surviving.WaitAsync(TimeSpan.FromSeconds(10));
        check(Computations()==6&&survivor.Corrected.Segments.SequenceEqual(api.Corrected.Segments),
            "The surviving client completes the only shared analysis");

        var beforeEviction=Computations();
        for(int i=0;i<9;i++)await cache.AnalyzeAsync(Request(AnalysisFeatures.Density,level:"eviction-"+i),90,default);
        await cache.AnalyzeAsync(density,90,default);
        check(Computations()==beforeEviction+10,"Least recently used result is evicted after enough distinct maps");
    }
}
