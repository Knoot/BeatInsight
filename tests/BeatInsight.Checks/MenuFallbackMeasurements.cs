using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using BeatInsight.Core;
using BeatInsight.Formats;
using BeatInsight.Tooling;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class MenuFallbackMeasurements
{
    internal static void Run()
    {
        string output=LocalArtifacts.PathFor("menu-fallback-measurements");Directory.CreateDirectory(output);
        var rows=new List<object>();var retained=new List<WeakReference>();
        using var cancellation=new CancellationTokenSource();
        foreach(int count in new[]{1000,10000})foreach(string kind in new[]{"plain","player","shared-scale"})
        {
            string folder=Path.Combine(output,$"{kind}-{count}");Directory.CreateDirectory(folder);
            PreparationMeasurements.WriteFixture(folder,count,"plain");
            string file=Path.Combine(folder,"map.dat");var root=JObject.Parse(File.ReadAllText(file));
            int events=0;
            if(kind!="plain")
            {
                var animations=new JArray();
                if(kind=="player")animations.Add(new JObject{["b"]=0,["t"]="AssignPlayerToTrack",["d"]=new JObject{["track"]="shared"}});
                for(int i=0;i<500;i++)animations.Add(new JObject{["b"]=i*.5,["t"]="AnimateTrack",
                    ["d"]=new JObject{["track"]="shared",["duration"]=1,["scale"]=JArray.Parse("[[0.5,0.5,0.5,0],[1,1,1,1]]")}});
                if(kind=="shared-scale")foreach(var note in root["colorNotes"]!)note["customData"]=new JObject{["track"]="shared"};
                root["customData"]=new JObject{["customEvents"]=animations};events=animations.Count;
                File.WriteAllText(file,root.ToString(Formatting.None));
            }
            float[]? fullGraph=null;
            foreach(var features in new[]{new MenuVisibility().Features,AnalysisFeatures.Density})
            {
                var request=new SelectedMapRequest("diagnostic","Standard","Expert",3,file,features:features);
                var first=Measure(request,kind,retained,cancellation.Token);
                var warm=Enumerable.Range(0,3).Select(_=>Measure(request,kind,retained,cancellation.Token)).ToArray();
                if(warm.Any(sample=>sample.Digest!=first.Digest))throw new InvalidOperationException("Repeated menu fallback results changed.");
                if(features!=AnalysisFeatures.Density)fullGraph=first.Graph;
                else if(!first.Graph.SequenceEqual(fullGraph!))throw new InvalidOperationException("Selective and fallback density disagree.");
                rows.Add(new{kind,notes=count,events,features=features.ToString(),firstMilliseconds=first.Milliseconds,
                    warmMedianMilliseconds=warm.Select(s=>s.Milliseconds).Order().ElementAt(1),
                    warmMedianAllocatedBytes=warm.Select(s=>s.Bytes).Order().ElementAt(1),
                    noteError=first.NoteError,independentDensity=first.Fallback,digest=first.Digest});
            }
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(r=>r.IsAlive);if(alive!=0)throw new InvalidOperationException("Completed menu results were retained.");
        string report=JsonConvert.SerializeObject(new{profile=LocalMap.AnalysisProfileVersion,completedUtc=DateTime.UtcNow,
            completedLoads=retained.Count,retainedResults=alive,measurements=rows,
            scope="Actual SelectedMapAnalyzer with a live token, synthetic 0/500/501 event contexts; no history files, Unity, cancellation latency, peak memory or timing pass threshold. Per-thread allocations exclude validation/digest after analysis."},Formatting.Indented);
        File.WriteAllText(Path.Combine(output,"report.json"),report);Console.WriteLine(report);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (double Milliseconds,long Bytes,string Digest,float[] Graph,string? NoteError,bool Fallback) Measure(
        SelectedMapRequest request,string kind,List<WeakReference> retained,CancellationToken token)
    {
        long allocated=GC.GetAllocatedBytesForCurrentThread();var clock=Stopwatch.StartNew();
        var result=SelectedMapAnalyzer.Load(request,token);
        clock.Stop();long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        bool full=request.Features!=AnalysisFeatures.Density;
        if(result.Corrected.Segments.Length!=90)throw new InvalidOperationException("Requested menu density is missing.");
        if(full)
        {
            if(result.SquatCount!=0)throw new InvalidOperationException("Empty obstacles must preserve the independent zero counter.");
            if(kind=="plain"?result.NoteError!=null:result.NoteError==null||!result.IndependentDensity)
                throw new InvalidOperationException("Unexpected nominal/partial menu status.");
        }
        if((!full||kind!="plain")&&(result.Corrected.LeftBins.Length!=0||result.Corrected.RightBins.Length!=0))
            throw new InvalidOperationException("Hidden/unsupported swing bins were prepared.");
        string digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(result))));
        retained.Add(new WeakReference(result));
        return(clock.Elapsed.TotalMilliseconds,bytes,digest,result.Corrected.Segments,result.NoteError,result.IndependentDensity);
    }
}
