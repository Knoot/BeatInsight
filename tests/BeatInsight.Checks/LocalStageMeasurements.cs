using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using BeatInsight.Core;
using BeatInsight.Formats;
using BeatInsight.Tooling;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class LocalStageMeasurements
{
    internal static void Run(string directory,string baselineFile,string manifestFile,string jumpFile)
    {
        var baseline=JArray.Parse(File.ReadAllText(baselineFile)).ToDictionary(r=>(string)r["source"]!,StringComparer.Ordinal);
        var manifest=(JArray)JObject.Parse(File.ReadAllText(manifestFile))["cases"]!;
        if(manifest.Count<3)throw new InvalidDataException("Expected at least three pinned resource cases.");
        var jump=JsonConvert.DeserializeObject<JumpSettingsSnapshot>(File.ReadAllText(jumpFile))!;
        var results=new List<object>();var retained=new List<WeakReference>();
        foreach(var entry in manifest.Take(3))
        {
            string source=(string)entry["source"]!;
            if(Path.GetFileName(source)!=source)throw new InvalidDataException("Source identifier must be a local filename.");
            string priorFile=Path.Combine(directory,source);
            if(!File.Exists(priorFile)){results.Add(new{source,status="unavailable"});continue;}
            var selected=JObject.Parse(File.ReadAllText(priorFile))["request"]!.ToObject<MapCase>()!;
            if(selected.Characteristic!=(string?)entry["characteristic"]||selected.Difficulty!=(string?)entry["difficulty"])
                throw new InvalidDataException("Manifest selection changed.");
            string file=LocalMap.SafePath(selected.Folder,selected.File);
            if(!File.Exists(file)){results.Add(new{source,status="unavailable"});continue;}
            if(new FileInfo(file).Length>32*1024*1024)throw new InvalidDataException("Source exceeds the explicit 32 MiB bound.");
            var request=new SelectedMapRequest(source,selected.Characteristic,selected.Difficulty,
                selected.Difficulty switch{"Easy"=>0,"Normal"=>1,"Hard"=>2,"Expert"=>3,"ExpertPlus"=>4,_=>throw new InvalidDataException("Unknown difficulty")},
                file,features:new MenuVisibility().Features,jumpSettings:jump);
            var expected=baseline[source];LocalResourceMeasurements.CheckContext(selected,request,expected);
            results.Add(Stages(selected,request,expected,source,(string?)entry["name"],retained));
            LocalResourceMeasurements.CheckContext(selected,request,expected);
            Console.WriteLine("Measured stages "+source);
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(r=>r.IsAlive);if(alive!=0)throw new InvalidOperationException("Stage controls retained completed maps.");
        var report=new{profile=LocalMap.AnalysisProfileVersion,completedUtc=DateTime.UtcNow,results,retainedMaps=alive,
            scope="First three pinned real-file contexts, one actual CaptureFileSourceWithContext per map; immutable source acquisition excluded, same captured source reused across masks; one control/warmup and three measured calls for each production preparation mask; outcomes stable, duration/source hash and density checked; masks are isolated cost controls, not an instrumented full-pipeline trace or exact retry count; source reads may warm OS cache; thread allocations, no peak heap, game or cancellation-latency claim"};
        string folder=LocalArtifacts.PathFor("local-stage-measurements");Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"report.json"),JsonConvert.SerializeObject(report,Formatting.Indented));
        Console.WriteLine("Local stage report completed.");
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Stages(MapCase selected,SelectedMapRequest request,JToken expected,string source,string? name,List<WeakReference> retained)
    {
        using var cancellation=new CancellationTokenSource();
        var capture=typeof(LocalMap).GetMethod("CaptureFileSourceWithContext",BindingFlags.Static|BindingFlags.NonPublic)!;
        var load=(Func<AnalysisFeatures,bool,LoadedMap>)capture.Invoke(null,new object?[]{selected,request.JumpSettings,cancellation.Token,request.TimingPolicy})!;
        var stages=new List<object>();
        foreach(var stage in new[]{("full",request.Features,true),
            ("walls-identity",AnalysisFeatures.Squats|AnalysisFeatures.OwnDeaths,true),
            ("density",AnalysisFeatures.Density,false),
            ("identity-control",AnalysisFeatures.OwnDeaths,true)})
        {
            var control=Measure(load,stage.Item1,stage.Item2,stage.Item3,expected,retained);
            var warm=Enumerable.Range(0,3).Select(_=>Measure(load,stage.Item1,stage.Item2,stage.Item3,expected,retained)).ToArray();
            if(warm.Any(s=>s.Outcome!=control.Outcome))throw new InvalidOperationException("Isolated stage outcome changed between repeats.");
            stages.Add(new{name=stage.Item1,features=(int)stage.Item2,includeSwingWindowWalls=stage.Item3,outcome=control.Outcome,
                medianAllocatedBytes=warm.Select(s=>s.Bytes).Order().ElementAt(1),medianMilliseconds=warm.Select(s=>s.Milliseconds).Order().ElementAt(1)});
        }
        return new{source,name,selected.Characteristic,selected.Difficulty,mapSha256=(string?)expected["mapSha256"],stages};
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static (long Bytes,double Milliseconds,string Outcome) Measure(Func<AnalysisFeatures,bool,LoadedMap> load,string stage,AnalysisFeatures features,bool walls,JToken expected,List<WeakReference> retained)
    {
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        long allocated=GC.GetAllocatedBytesForCurrentThread(),start=Stopwatch.GetTimestamp();
        LoadedMap? map=null;NotSupportedException? refusal=null;
        try{map=load(features,walls);}catch(NotSupportedException e){refusal=e;}
        long stop=Stopwatch.GetTimestamp(),bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        if(map!=null)
        {
            if(map.Input.Duration!=(float?)expected["analysisContext"]?["duration"]||BeatmapFingerprint.Compute(map.Json)!=(string?)expected["mapSha256"])
                throw new InvalidDataException("Prepared stage source/duration changed.");
            if(stage is "identity-control" or "walls-identity"&&map.Input.Notes.Length!=0)
                throw new InvalidDataException("Note-free mask prepared notes.");
            if(stage=="density"&&expected["densitySha256"]?.Type==JTokenType.String)
            {
                var density=CompatibleAnalysis.Analyze(map.Input,reproduceKnownDefects:false,features:AnalysisFeatures.Density);
                if(BeatmapFingerprint.Compute(JsonConvert.SerializeObject(density.Segments))!=(string?)expected["densitySha256"])
                    throw new InvalidDataException("Isolated density differs from full-menu baseline.");
            }
            retained.Add(new WeakReference(map));
        }
        else if(stage=="identity-control"||stage=="density"&&expected["densitySha256"]?.Type==JTokenType.String)
            throw new InvalidOperationException("Available independent stage was refused.",refusal);
        return(bytes,(stop-start)*1000d/Stopwatch.Frequency,map!=null?"loaded":refusal!.GetType().Name+": "+refusal.Message);
    }
}
