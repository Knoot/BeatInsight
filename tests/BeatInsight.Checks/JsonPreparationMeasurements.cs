using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BeatInsight.Formats;
using BeatInsight.Tooling;
using Newtonsoft.Json.Linq;

// Explicit bounded measurements; no CI timing threshold or Unity heap inference.
internal static class JsonPreparationMeasurements
{
    static readonly Func<string,CancellationToken,JObject> Parse=(Func<string,CancellationToken,JObject>)
        typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.CancellationJson")!
        .GetMethod("Parse",BindingFlags.NonPublic|BindingFlags.Static)!
        .CreateDelegate(typeof(Func<string,CancellationToken,JObject>));
    static readonly Func<TextReader,CancellationToken,JObject> Read=(Func<TextReader,CancellationToken,JObject>)
        typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.CancellationJson")!
        .GetMethod("Read",BindingFlags.NonPublic|BindingFlags.Static)!
        .CreateDelegate(typeof(Func<TextReader,CancellationToken,JObject>));

    internal static void Run()
    {
        var rows=new List<object>();var retained=new List<WeakReference>();
        foreach(int notes in new[]{1000,10000})foreach(bool shared in new[]{false,true})
        {
            var source=Fixture(notes,shared);string json=source.ToString(Newtonsoft.Json.Formatting.None);
            string fingerprint=source.ToString(Newtonsoft.Json.Formatting.None);
            using var available=new CancellationTokenSource();
            foreach(string operation in new[]{"parse","cancelable-parse","deep-clone"})
            {
                var first=Measure(operation,json,source,available.Token,retained);
                var warm=Enumerable.Range(0,3).Select(_=>Measure(operation,json,source,available.Token,retained)).ToArray();
                rows.Add(new{notes,shared,characters=json.Length,operation,first,
                    warmMedianMilliseconds=warm.Select(s=>s.Milliseconds).Order().ElementAt(1),
                    warmMedianAllocatedBytes=warm.Select(s=>s.AllocatedBytes).Order().ElementAt(1),
                    warmMaxBoundaryHeapBytes=warm.Max(s=>s.BoundaryHeapBytes)});
            }
            var cancel=new List<object>();
            foreach(double fraction in new[]{.1,.5,.9})
            {
                using var cancellation=new CancellationTokenSource();
                using var reader=new CancelAtReader(json,(int)(json.Length*fraction),cancellation);
                long before=GC.GetAllocatedBytesForCurrentThread();var clock=Stopwatch.StartNew();bool canceled=false;
                try{Read(reader,cancellation.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancellation.Token){canceled=true;}
                clock.Stop();
                if(!canceled||reader.Characters>=json.Length||reader.ReadsAfterCancellation!=0)
                    throw new InvalidOperationException("JSON reader failed to stop at the cancellation boundary.");
                cancel.Add(new{fraction,reader.Characters,reader.ReadsAfterCancellation,
                    elapsedMilliseconds=clock.Elapsed.TotalMilliseconds,
                    returnAfterCancellationMilliseconds=(Stopwatch.GetTimestamp()-reader.CanceledTimestamp)*1000d/Stopwatch.Frequency,
                    allocatedBytes=GC.GetAllocatedBytesForCurrentThread()-before});
            }
            if(fingerprint!=source.ToString(Newtonsoft.Json.Formatting.None))throw new InvalidOperationException("Measurement mutated the source tree.");
            rows.Add(new{notes,shared,cancellation=cancel});
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(w=>w.IsAlive);if(alive!=0)throw new InvalidOperationException("Measurement retained completed parse/clone trees.");
        string directory=LocalArtifacts.PathFor("json-preparation-measurements");Directory.CreateDirectory(directory);
        var report=new{profile=LocalMap.AnalysisProfileVersion,completedUtc=DateTime.UtcNow,
            runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            architecture=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            serverGc=System.Runtime.GCSettings.IsServerGC,processorCount=Environment.ProcessorCount,
            measurements=rows,
            completedOperations=retained.Count,retainedTrees=alive,
            scope="Bounded synthetic plain/shared-track event/definition JSON; parse and full DeepClone measured separately, one first plus three warm samples; current-thread allocations and total managed heap only at operation boundaries, not peak heap; deterministic cancellation during reader buffer fill, no scheduler latency, full map analysis, Unity, frame cost or clone cancellation claim; DeepClone has no cancellation token; no timing pass threshold"};
        string output=Path.Combine(directory,"report.json");File.WriteAllText(output,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(File.ReadAllText(output));
    }

    internal readonly record struct Sample(double Milliseconds,long AllocatedBytes,long BoundaryHeapBytes);
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Sample Measure(string operation,string json,JObject source,CancellationToken token,List<WeakReference> retained)
    {
        long before=GC.GetAllocatedBytesForCurrentThread();var clock=Stopwatch.StartNew();
        JObject result=operation switch{"parse"=>Parse(json,default),"cancelable-parse"=>Parse(json,token),_ =>(JObject)source.DeepClone()};
        clock.Stop();long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        long heap=GC.GetTotalMemory(false);
        if(!JToken.DeepEquals(source,result)||ReferenceEquals(source,result))throw new InvalidOperationException("JSON operation changed content or reused the root.");
        if(operation=="deep-clone")
        {
            result["measurementOnly"]=true;
            if(source["measurementOnly"]!=null)throw new InvalidOperationException("Clone shared source mutations.");
        }
        retained.Add(new WeakReference(result));return new(clock.Elapsed.TotalMilliseconds,allocated,heap);
    }

    static JObject Fixture(int count,bool shared)
    {
        var notes=new JArray();var events=new JArray();var definitions=new JObject();
        for(int i=0;i<count;i++)
        {
            var note=new JObject{["b"]=i*.5,["x"]=i%4,["y"]=i%3,["c"]=i%2,["d"]=1};
            if(shared)note["customData"]=new JObject{["track"]=new JArray("shared",$"group-{i%16}"),["animation"]=new JObject{["offsetPosition"]=$"curve-{i%32}"}};
            notes.Add(note);
        }
        if(shared)
        {
            for(int d=0;d<32;d++)definitions[$"curve-{d}"]=new JArray(Enumerable.Range(0,128).Select(k=>new JArray(0,(127-k)/127d,0,k/127d)));
            for(int e=0;e<count/10;e++)events.Add(new JObject{["b"]=e*4,["t"]="AnimateTrack",["d"]=new JObject{["track"]=new JArray("shared",$"group-{e%16}"),["duration"]=8,["offsetPosition"]=$"curve-{e%32}"}});
        }
        return new JObject{["version"]="3.3.0",["colorNotes"]=notes,["customData"]=new JObject{["customEvents"]=events,["pointDefinitions"]=definitions}};
    }

    sealed class CancelAtReader : TextReader
    {
        readonly string value;readonly int boundary;readonly CancellationTokenSource cancellation;
        internal int Characters,ReadsAfterCancellation;internal long CanceledTimestamp;
        internal CancelAtReader(string value,int boundary,CancellationTokenSource cancellation)
        {this.value=value;this.boundary=boundary;this.cancellation=cancellation;}
        public override int Read(char[] buffer,int index,int count)
        {
            if(cancellation.IsCancellationRequested)ReadsAfterCancellation++;
            int length=Math.Min(count,Math.Min(value.Length-Characters,boundary-Characters));
            value.CopyTo(Characters,buffer,index,length);Characters+=length;
            if(Characters==boundary&&!cancellation.IsCancellationRequested)
            {CanceledTimestamp=Stopwatch.GetTimestamp();cancellation.Cancel();}
            return length;
        }
    }
}
