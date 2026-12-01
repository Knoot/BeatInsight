using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BeatInsight.Core;
using BeatInsight.Formats;
using BeatInsight.Tooling;

// Isolated masks are cost controls, not instrumentation or a copied menu pipeline.
internal static class FallbackStageMeasurements
{
    internal static void Run()
    {
        var results=new List<object>();var retained=new List<WeakReference>();
        foreach(int count in new[]{1000,10000})
        {
            var request=AnalysisResourceFixtures.Create(count,"shared-player");
            var stages=new List<object>();long relevantSum=0;
            foreach(var stage in new[]{("full-refusal",new MenuVisibility().Features,true),
                ("walls-identity",AnalysisFeatures.Squats|AnalysisFeatures.OwnDeaths,true),
                ("independent-density",AnalysisFeatures.Density,false),
                ("identity-only-control",AnalysisFeatures.OwnDeaths,true)})
            {
                Stage(request,stage.Item1,stage.Item2,stage.Item3,count,retained);
                var warm=Enumerable.Range(0,3).Select(_=>Stage(request,stage.Item1,stage.Item2,stage.Item3,count,retained)).ToArray();
                long bytes=warm.Select(s=>s.Bytes).Order().ElementAt(1);
                if(stage.Item1!="identity-only-control")relevantSum+=bytes;
                stages.Add(new{name=stage.Item1,features=(int)stage.Item2,includeSwingWindowWalls=stage.Item3,
                    medianMilliseconds=warm.Select(s=>s.Milliseconds).Order().ElementAt(1),medianAllocatedBytes=bytes,
                    outcome=warm[0].Outcome});
            }
            Pipeline(request,count,retained);
            var full=Enumerable.Range(0,3).Select(_=>Pipeline(request,count,retained)).ToArray();
            long fullBytes=full.Select(s=>s.Bytes).Order().ElementAt(1);
            results.Add(new{notes=count,stages,pipelineMedianAllocatedBytes=fullBytes,
                pipelineMedianMilliseconds=full.Select(s=>s.Milliseconds).Order().ElementAt(1),
                relevantIsolatedMedianSumBytes=relevantSum,pipelineMinusIsolatedSumBytes=fullBytes-relevantSum});
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(w=>w.IsAlive);if(alive!=0)throw new InvalidOperationException("Fallback stage controls retained completed maps/results.");
        var report=new{profile=LocalMap.AnalysisProfileVersion,completedUtc=DateTime.UtcNow,results,retainedMapsAndResults=alive,
            scope="One warmup plus three measured samples per isolated LocalMap document mask and actual full SelectedMapAnalyzer.Load; source inspection identifies typed note refusal, empty-wall success and independent density as relevant paths for this fixture; no runtime call instrumentation, exact pass-count trace, stage-specific cancellation or peak heap; thread allocations and timings are observations, no CI performance threshold"};
        string folder=LocalArtifacts.PathFor("fallback-stage-measurements");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"report.json");File.WriteAllText(path,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(File.ReadAllText(path));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (double Milliseconds,long Bytes,string Outcome) Stage(SelectedMapRequest request,string stage,AnalysisFeatures features,bool walls,int count,List<WeakReference> retained)
    {
        using var cancellation=new CancellationTokenSource();long allocated=GC.GetAllocatedBytesForCurrentThread(),start=Stopwatch.GetTimestamp();
        LoadedMap? map=null;NotSupportedException? refusal=null;
        try{map=LocalMap.LoadDocuments(request.Documents!,request.Characteristic,request.Difficulty,features,walls,null,cancellation.Token);}
        catch(NotSupportedException e){refusal=e;}
        double milliseconds=(Stopwatch.GetTimestamp()-start)*1000d/Stopwatch.Frequency;long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        if(stage=="full-refusal")
        {
            if(refusal?.GetType().Name!="NoteContextUnavailableException"||map!=null)throw new InvalidOperationException("Expected typed note-context refusal.");
        }
        else if(refusal!=null||map==null||map.Input.Notes.Length!=(stage=="independent-density"?count:0)||map.Input.Duration<=0)
            throw new InvalidOperationException("Isolated fallback mask took an unexpected path.");
        if(map!=null)retained.Add(new WeakReference(map));
        return(milliseconds,bytes,refusal?.GetType().Name??"loaded");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (double Milliseconds,long Bytes) Pipeline(SelectedMapRequest request,int count,List<WeakReference> retained)
    {
        using var cancellation=new CancellationTokenSource();long allocated=GC.GetAllocatedBytesForCurrentThread(),start=Stopwatch.GetTimestamp();
        var result=SelectedMapAnalyzer.Load(request,cancellation.Token);
        double milliseconds=(Stopwatch.GetTimestamp()-start)*1000d/Stopwatch.Frequency;long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        if(result.NoteError==null||!result.IndependentDensity||result.SquatCount!=0||result.Duration!=count*.25f+1
            ||result.BeatmapSha256!=BeatmapFingerprint.Compute(request.Documents!.BeatmapJson))throw new InvalidOperationException("Full fallback result changed its expected semantics or source fingerprint.");
        retained.Add(new WeakReference(result));return(milliseconds,bytes);
    }
}
