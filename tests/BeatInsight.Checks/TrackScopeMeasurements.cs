using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using BeatInsight.Formats;
using BeatInsight.Tooling;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class TrackScopeMeasurements
{
    delegate bool Original(JObject root,JArray events,bool notes,bool walls,out JArray selected);
    delegate bool ReadOnly(JObject root,JArray events,bool notes,bool walls,out IReadOnlyList<JToken> selected,CancellationToken token);
    internal static void Run()
    {
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        var type=typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleTrackScope")!;
        var modern=type.GetMethod("TrySelectReadOnly",flags);
        var read=modern==null?null:(ReadOnly)modern.CreateDelegate(typeof(ReadOnly));
        var original=read!=null?null:(Original)type.GetMethod("TrySelect",flags)!.CreateDelegate(typeof(Original));
        var results=new List<object>();var retained=new List<WeakReference>();
        foreach(int count in new[]{100,1000})foreach(string kind in new[]{"selected","unrelated","environment","invalid"})
        {
            var events=new JArray(Enumerable.Range(0,count).Select(i=>new JObject{["b"]=i,["t"]="AnimateTrack",["d"]=new JObject{
                ["track"]=kind=="unrelated"?"other":"notes",["duration"]=1,["offsetPosition"]=new JArray(Enumerable.Range(0,128).Select(k=>new JArray(0,0,0,k/127d)))}}));
            var root=JObject.Parse("""{"colorNotes":[{"b":1,"c":0,"customData":{"track":"notes"}}]}""");
            root["customData"]=new JObject{["customEvents"]=events};
            if(kind=="environment")root["customData"]!["environment"]=new JArray(new JObject{["track"]="notes"});
            if(kind=="invalid")events[count-1]!["d"]!["duration"]=-1;
            string before=root.ToString();
            Measure(root,events,kind,read,original,retained);
            var warm=Enumerable.Range(0,3).Select(_=>Measure(root,events,kind,read,original,retained)).ToArray();
            if(root.ToString()!=before)throw new InvalidOperationException("Track scope changed its source.");
            results.Add(new{events=count,framesPerEvent=128,kind,medianAllocatedBytes=warm.Select(s=>s.Bytes).Order().ElementAt(1),medianMilliseconds=warm.Select(s=>s.Milliseconds).Order().ElementAt(1)});
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(r=>r.IsAlive);if(alive!=0)throw new InvalidOperationException("Track scope retained result collections.");
        var report=new{profile=LocalMap.AnalysisProfileVersion,mode=read==null?"cloned":"read-only",results,operations=32,retainedResultCollections=alive,
            scope="Actual scoped event selector on pre-parsed synthetic event curves; source preparation/equality/validation excluded from timings; one warmup and three measured calls per fixture; old API has no token, read-only API uses live token; no full-menu/heap peak/game/upper latency claim"};
        string folder=LocalArtifacts.PathFor("track-scope-measurements");Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"report.json"),JsonConvert.SerializeObject(report,Formatting.Indented));
        Console.WriteLine(JsonConvert.SerializeObject(report,Formatting.Indented));
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static (long Bytes,double Milliseconds) Measure(JObject root,JArray events,string kind,ReadOnly? read,Original? original,List<WeakReference> retained)
    {
        using var cancellation=new CancellationTokenSource();
        long allocated=GC.GetAllocatedBytesForCurrentThread(),start=Stopwatch.GetTimestamp();
        IReadOnlyList<JToken>? selected=null;JArray? old=null;
        bool accepted=read!=null?read(root,events,true,false,out selected!,cancellation.Token):original!(root,events,true,false,out old!);
        long stop=Stopwatch.GetTimestamp(),bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        if(accepted!=(kind is "selected" or "unrelated")||accepted&&(selected?.Count??old!.Count)!=(kind=="selected"?events.Count:0))
            throw new InvalidOperationException("Unexpected scoped event decision.");
        retained.Add(new WeakReference((object?)selected??old!));
        return(bytes,(stop-start)*1000d/Stopwatch.Frequency);
    }
}
