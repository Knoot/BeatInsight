using System.Diagnostics;
using System.Text.Json;
using BeatInsight.Core;
using BeatInsight.Formats;
using BeatInsight.Tooling;

internal static class SharedAnalysisCacheMeasurements
{
    internal static async Task Run()
    {
        var rows=new List<object>();
        foreach(string kind in new[]{"plain","shared-scale","shared-player","shared-rotation"})
        {
            var request=AnalysisResourceFixtures.Create(10000,kind);
            var cache=new SharedMapAnalysisCache();
            SelectedMapAnalyzer.Load(request); // Warm JIT before measuring the original path.
            rows.Add(await Measure(kind,"uncached",()=>Task.FromResult(SelectedMapAnalyzer.Load(request))));
            rows.Add(await Measure(kind,"cache-cold",()=>cache.AnalyzeAsync(request,0,default)));
            for(int i=0;i<3;i++)rows.Add(await Measure(kind,"cache-warm",()=>cache.AnalyzeAsync(request,0,default)));
            if(kind=="plain")
            {
                var api=new SelectedMapRequest(request.LevelId,request.Characteristic,request.Difficulty,request.DifficultyRank,"",
                    features:AnalysisFeatures.Density,documents:request.Documents);
                rows.Add(await Measure(kind,"menu-to-api",()=>cache.AnalyzeAsync(api,90,default)));
            }
            cache.Clear();
        }
        var folder=LocalArtifacts.PathFor("shared-analysis-cache");
        Directory.CreateDirectory(folder);
        var report=Path.Combine(folder,"measurements.json");
        File.WriteAllText(report,JsonSerializer.Serialize(new {profile=LocalMap.AnalysisProfileVersion,rows},
            new JsonSerializerOptions {WriteIndented=true}));
        Console.WriteLine(report);
    }

    static async Task<object> Measure(string kind,string scenario,Func<Task<SelectedMapAnalysis>> analyze)
    {
        var before=GC.GetTotalAllocatedBytes(precise:true);
        var timer=Stopwatch.StartNew();
        var output=await analyze();
        timer.Stop();
        long allocatedBytes=GC.GetTotalAllocatedBytes(precise:true)-before;
        if(output.Corrected.Segments.Length!=90)throw new InvalidOperationException("Expected density result.");
        return new {kind,scenario,milliseconds=timer.Elapsed.TotalMilliseconds,allocatedBytes};
    }
}
