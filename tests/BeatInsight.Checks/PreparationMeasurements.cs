using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BeatInsight.Core;
using BeatInsight.Formats;
using BeatInsight.Tooling;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// An explicit, bounded measurement command; timing is evidence, not a CI threshold.
internal static class PreparationMeasurements
{
    internal static void Run(bool cancelable=false,bool longArcDefinitions=false)
    {
        string output=LocalArtifacts.PathFor("preparation-measurements");
        Directory.CreateDirectory(output);
        var measurements=new List<object>();
        var retained=new List<WeakReference>();
        using var cancellation=new CancellationTokenSource();
        var token=cancelable?cancellation.Token:default;
        var masks=new[]{AnalysisFeatures.OwnDeaths,AnalysisFeatures.FirstNotes,
            AnalysisFeatures.Density,AnalysisFeatures.Average|AnalysisFeatures.Peak|
            AnalysisFeatures.Median|AnalysisFeatures.FirstNotes|AnalysisFeatures.Density};
        foreach(int count in new[]{1000,10000})
        foreach(string kind in longArcDefinitions?new[]{"long-named-arcs"}:new[]{"plain","inline-arcs","named-arcs"})
        {
            string folder=Path.Combine(output,$"{kind}-{count}");Directory.CreateDirectory(folder);
            WriteFixture(folder,count,kind);
            var selected=LocalMap.Cases(folder).Single();
            foreach(var mask in masks)
            {
                var cold=Measure(selected,mask,count,kind,retained,token);
                var warm=Enumerable.Range(0,3).Select(_=>Measure(selected,mask,count,kind,retained,token)).ToArray();
                measurements.Add(new {kind,notes=count,features=mask.ToString(),
                    firstMilliseconds=cold.Milliseconds,
                    warmMedianMilliseconds=warm.Select(s=>s.Milliseconds).Order().ElementAt(1),
                    warmMedianAllocatedBytes=warm.Select(s=>s.Bytes).Order().ElementAt(1)});
            }
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(r=>r.IsAlive);
        if(alive!=0)throw new InvalidOperationException("Preparation retained completed map/results.");
        string report=Path.Combine(output,longArcDefinitions?"report-arc-definitions.json":cancelable?"report-cancelable.json":"report.json");
        File.WriteAllText(report,System.Text.Json.JsonSerializer.Serialize(new {
            profile=LocalMap.AnalysisProfileVersion,cancelable,longArcDefinitions,completedUtc=DateTime.UtcNow,
            runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            measurements,retainedMapsAndResults=alive,completedLoads=retained.Count/2,
            scope="Synthetic local load plus core analysis, warm file cache, no Unity/menu cache, cancellation or frame profiling. Allocations are per calling thread; first sample includes JIT effects. No timing pass threshold."
        },new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(File.ReadAllText(report));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (double Milliseconds,long Bytes) Measure(MapCase selected,AnalysisFeatures mask,int count,string kind,List<WeakReference> retained,CancellationToken token)
    {
        long allocated=GC.GetAllocatedBytesForCurrentThread();var clock=Stopwatch.StartNew();
        var map=LocalMap.Load(selected,mask,false,null,token);
        var result=CompatibleAnalysis.Analyze(map.Input,reproduceKnownDefects:false,features:mask);
        clock.Stop();long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        bool hidden=mask==AnalysisFeatures.OwnDeaths;
        if(map.Input.Notes.Length!=(hidden?0:count))throw new InvalidOperationException("Unexpected prepared note count.");
        bool bins=(mask&(AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median))!=0;
        if(bins&&(result.LeftBins.Length==0||result.RightBins.Length==0))throw new InvalidOperationException("Requested swing bins are missing.");
        if(!bins&&(result.LeftBins.Length!=0||result.RightBins.Length!=0))throw new InvalidOperationException("Hidden swing bins were prepared.");
        if((mask&AnalysisFeatures.Density)==0&&result.Segments.Length!=0)throw new InvalidOperationException("Hidden density was prepared.");
        if((mask&AnalysisFeatures.Density)!=0&&result.Segments.Length==0)throw new InvalidOperationException("Requested density is missing.");
        if(!hidden&&kind!="plain"&&mask!=AnalysisFeatures.Density&&!map.Features.Contains("noodle-nominal-arc-animation"))
            throw new InvalidOperationException("Animated fixture missed the nominal arc path.");
        retained.Add(new WeakReference(map));retained.Add(new WeakReference(result));
        return(clock.Elapsed.TotalMilliseconds,bytes);
    }

    internal static void WriteFixture(string folder,int count,string kind)
    {
        var notes=new JArray();var arcs=new JArray();
        bool named=kind is ("named-arcs" or "long-named-arcs");
        var curve=kind=="long-named-arcs"?new JArray(Enumerable.Range(0,256).Select(i=>
            new JArray(0,4d*(255-i)/255,3d*(255-i)/255,-.99+1.79*i/255))):JArray.Parse("[[0,4,3,-0.99],[0,0,0,0.8]]");
        for(int i=0;i<count;i++)notes.Add(new JObject{["b"]=i*.5,["x"]=i%2==0?0:1,["y"]=0,["c"]=(i/2)%2,["d"]=1});
        if(kind!="plain")for(int i=0;i<count;i+=2)
            arcs.Add(new JObject{["b"]=i*.5,["x"]=0,["y"]=0,["c"]=(i/2)%2,["d"]=1,
                ["tb"]=(i+1)*.5,["tx"]=1,["ty"]=0,["tc"]=1,
                ["customData"]=new JObject{["animation"]=new JObject{
                    ["offsetPosition"]=named?new JValue("arc"):curve.DeepClone()}}});
        var root=new JObject{["version"]="3.3.0",["colorNotes"]=notes,["sliders"]=arcs};
        if(named)root["customData"]=new JObject{["pointDefinitions"]=new JObject{["arc"]=curve.DeepClone()}};
        var info=new JObject{["version"]="4.0.1",["audio"]=new JObject{["bpm"]=120,["songDuration"]=count*.25+1},
            ["difficultyBeatmaps"]=new JArray(new JObject{["characteristic"]="Standard",["difficulty"]="Expert",
                ["beatmapDataFilename"]="map.dat",["customData"]=new JObject{["requirements"]=new JArray("Noodle Extensions")}})};
        File.WriteAllText(Path.Combine(folder,"Info.dat"),info.ToString(Formatting.None));
        File.WriteAllText(Path.Combine(folder,"map.dat"),root.ToString(Formatting.None));
    }
}
