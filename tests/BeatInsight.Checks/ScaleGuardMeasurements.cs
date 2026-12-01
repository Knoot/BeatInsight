using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BeatInsight.Formats;
using BeatInsight.Tooling;
using Newtonsoft.Json.Linq;

internal static class ScaleGuardMeasurements
{
    delegate bool RotationProject(JObject root,int major,string characteristic,out HashSet<string> affected,CancellationToken token);
    static readonly RotationProject Rotate=(RotationProject)typeof(LocalMap).Assembly
        .GetType("BeatInsight.Formats.NoodleNominalTrackRotation")!
        .GetMethod("ProjectCancelable",BindingFlags.NonPublic|BindingFlags.Static)!.CreateDelegate(typeof(RotationProject));
    static readonly Func<JObject,int,string,CancellationToken,bool> Project=(Func<JObject,int,string,CancellationToken,bool>)
        typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleNominalTrackScale")!
        .GetMethod("Project",BindingFlags.NonPublic|BindingFlags.Static)!
        .CreateDelegate(typeof(Func<JObject,int,string,CancellationToken,bool>));

    internal static void Run(bool rotation=false)
    {
        var results=new List<object>();var retained=new List<WeakReference>();
        foreach(int count in new[]{1000,10000})foreach(string kind in new[]{"accepted",rotation?"invalid-rotation":"invalid-scale","shared-environment","unsupported-event"})
        {
            JObject source=Fixture(count,kind,rotation);string before=source.ToString();
            var first=Measure(source,kind,rotation,retained);
            var warm=Enumerable.Range(0,3).Select(_=>Measure(source,kind,rotation,retained)).ToArray();
            if(before!=source.ToString())throw new InvalidOperationException("Scale guard measurement changed its source.");
            results.Add(new{notes=count,kind,firstMilliseconds=first.Milliseconds,
                warmMedianMilliseconds=warm.Select(s=>s.Milliseconds).Order().ElementAt(1),
                warmMedianAllocatedBytes=warm.Select(s=>s.Bytes).Order().ElementAt(1)});
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(w=>w.IsAlive);if(alive!=0)throw new InvalidOperationException("Scale guard retained working trees.");
        var report=new{profile=LocalMap.AnalysisProfileVersion,rotation,completedUtc=DateTime.UtcNow,
            runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,results,completedOperations=retained.Count,retainedTrees=alive,
            scope="Actual nominal scale/rotation Project guard on synthetic parsed trees with 1000/10000 shared-track notes, 32 definitions of 128 frames and one event per ten notes; input tree creation/cloning, source equality and assertions excluded from measured interval; one first and three warm samples; thread allocations, no peak heap or Unity/end-to-end cancellation claim"};
        string folder=LocalArtifacts.PathFor(rotation?"rotation-guard-measurements":"scale-guard-measurements");Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"report.json");File.WriteAllText(file,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(File.ReadAllText(file));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (double Milliseconds,long Bytes) Measure(JObject source,string kind,bool rotation,List<WeakReference> retained)
    {
        var working=(JObject)source.DeepClone();string before=working.ToString();
        using var token=new CancellationTokenSource();long start=GC.GetAllocatedBytesForCurrentThread();var clock=Stopwatch.StartNew();
        HashSet<string>? affected=null;
        bool accepted=rotation?Rotate(working,3,"Standard",out affected,token.Token):Project(working,3,"Standard",token.Token);clock.Stop();long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
        if(accepted!=(kind=="accepted"))throw new InvalidOperationException("Unexpected guard decision: "+kind);
        if(!accepted&&before!=working.ToString())throw new InvalidOperationException("Rejected guard changed its input.");
        if(accepted&&((JArray)working["customData"]!["customEvents"]!).Count!=0)throw new InvalidOperationException("Accepted scale events remain.");
        if(rotation&&(!accepted&&affected!.Count!=0||accepted&&!affected!.SetEquals(new[]{"shared"})))throw new InvalidOperationException("Unexpected affected rotation tracks.");
        retained.Add(new WeakReference(working));return(clock.Elapsed.TotalMilliseconds,bytes);
    }

    static JObject Fixture(int count,string kind,bool rotation)
    {
        var notes=new JArray(Enumerable.Range(0,count).Select(i=>new JObject{["b"]=i*.5,["x"]=i%4,["y"]=i%3,["c"]=i%2,["d"]=1,["customData"]=new JObject{["track"]="shared"}}));
        var events=new JArray(Enumerable.Range(0,count/10).Select(i=>new JObject{["b"]=i*4,["t"]="AnimateTrack",["d"]=new JObject{["track"]="shared",["duration"]=1,["scale"]=new JArray(.5,1,1)}}));
        if(rotation)foreach(var ev in events){var data=(JObject)ev["d"]!;data.Remove("scale");data["localRotation"]=JArray.Parse("[[0,0,0,0],[0,45,0,1]]");}
        var definitions=new JObject();for(int i=0;i<32;i++)definitions[$"curve-{i}"]=new JArray(Enumerable.Range(0,128).Select(k=>new JArray(0,k/127d,0,k/127d)));
        var root=new JObject{["version"]="3.3.0",["colorNotes"]=notes,["bombNotes"]=new JArray(),["obstacles"]=new JArray(),["sliders"]=new JArray(),["burstSliders"]=new JArray(),
            ["customData"]=new JObject{["customEvents"]=events,["pointDefinitions"]=definitions}};
        if(kind=="invalid-scale")events[events.Count-1]!["d"]!["scale"]=new JArray(0,1,1);
        if(kind=="invalid-rotation")events[0]!["d"]!["duration"]=-1;
        if(kind=="shared-environment")root["customData"]!["environment"]=new JArray(new JObject{["id"]="fixture",["lookupMethod"]="Exact",["track"]="shared"});
        if(kind=="unsupported-event")events.Insert(0,new JObject{["b"]=0,["t"]="AssignPlayerToTrack",["d"]=new JObject{["track"]="other-player"}});
        return root;
    }
}
