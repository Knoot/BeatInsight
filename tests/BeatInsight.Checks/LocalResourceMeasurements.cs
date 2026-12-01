using System.Diagnostics;
using System.Runtime.CompilerServices;
using BeatInsight.Core;
using BeatInsight.Formats;
using BeatInsight.Tooling;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class LocalResourceMeasurements
{
    internal static void Run(string directory,string baselineFile,string manifestFile,string jumpFile,string? timingFile=null)
    {
        var timings=timingFile==null?null:JObject.Parse(File.ReadAllText(timingFile));
        if(timings!=null&&(int?)timings["profile"]!=LocalMap.AnalysisProfileVersion)throw new InvalidDataException("Timing profile differs from current analysis.");
        var baseline=JArray.Parse(File.ReadAllText(baselineFile)).ToDictionary(r=>(string)r["source"]!,StringComparer.Ordinal);
        var manifest=(JArray)JObject.Parse(File.ReadAllText(manifestFile))["cases"]!;
        if(manifest.Count is <1 or >10||manifest.Select(r=>(string)r["source"]!).Distinct(StringComparer.Ordinal).Count()!=manifest.Count)
            throw new InvalidDataException("Supply one to ten distinct bounded source cases.");
        var jump=JsonConvert.DeserializeObject<JumpSettingsSnapshot>(File.ReadAllText(jumpFile))!;
        var samples=new List<object>();var cancellations=new List<object>();var retained=new List<WeakReference>();
        var contexts=new List<object>();
        foreach(var entry in manifest)
        {
            string source=(string)entry["source"]!;
            if(Path.GetFileName(source)!=source||!source.EndsWith(".result.json",StringComparison.Ordinal))
                throw new InvalidDataException("Source identifiers must be local case filenames.");
            var expected=baseline[source];
            if((string?)expected["status"] is not ("ready" or "partial"))throw new InvalidDataException("Expected an available baseline context.");
            string priorFile=Path.Combine(directory,source);
            if(!File.Exists(priorFile))
            {contexts.Add(new{source,name=(string?)entry["name"],status="unavailable",reason="missing bounded source case"});continue;}
            var prior=JObject.Parse(File.ReadAllText(priorFile));
            var selection=prior["request"]!.ToObject<MapCase>()!;
            if(selection.Characteristic!=(string?)entry["characteristic"]||selection.Difficulty!=(string?)entry["difficulty"])
                throw new InvalidDataException("Manifest selection disagrees with bounded source case.");
            string file=LocalMap.SafePath(selection.Folder,selection.File);
            if(!File.Exists(file))
            {contexts.Add(new{source,name=(string?)entry["name"],status="unavailable",reason="missing local map"});continue;}
            long bytes=new FileInfo(file).Length;
            if(bytes>32*1024*1024)throw new InvalidDataException("Source exceeds the explicit 32 MiB measurement limit.");
            var request=new SelectedMapRequest(source,selection.Characteristic,selection.Difficulty,
                selection.Difficulty switch{"Easy"=>0,"Normal"=>1,"Hard"=>2,"Expert"=>3,"ExpertPlus"=>4,_=>throw new InvalidDataException("Unknown difficulty")},
                file,features:new MenuVisibility().Features,jumpSettings:jump);
            CheckContext(selection,request,expected);
            contexts.Add(new{source,name=(string?)entry["name"],selection.Characteristic,selection.Difficulty,sourceBytes=bytes,
                mapSha256=(string?)expected["mapSha256"],infoSha256=(string?)expected["analysisContext"]?["infoSha256"],status=(string?)expected["status"]});
            int[] delays={25,100,300};
            if(timings==null)
                for(int repetition=0;repetition<3;repetition++)samples.Add(Measure(request,expected,source,repetition,retained));
            else
            {
                var pinned=((JArray)timings["contexts"]!).Single(c=>(string?)c["source"]==source);
                if((string?)pinned["mapSha256"]!=(string?)expected["mapSha256"]||(string?)pinned["infoSha256"]!=(string?)expected["analysisContext"]?["infoSha256"])
                    throw new InvalidDataException("Late-cancel timing input hashes differ from current context.");
                var values=((JArray)timings["samples"]!).Where(s=>(string?)s["source"]==source).Select(s=>(double)s["milliseconds"]!).OrderBy(v=>v).ToArray();
                if(values.Length!=3||values.Any(v=>!double.IsFinite(v)||v<=0))throw new InvalidDataException("Expected three finite positive timing samples.");
                delays=new[]{25,(int)Math.Min(5000,Math.Max(25,values[1]*.5)),(int)Math.Min(5000,Math.Max(25,values[1]*.9))}.Distinct().ToArray();
            }
            foreach(int delay in delays)cancellations.Add(AnalysisResourceMeasurements.Cancel(request,source,delay,retained,result=>ValidateResult(result,expected,source)));
            CheckContext(selection,request,expected);
            Console.WriteLine("Measured "+source);
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(r=>r.IsAlive);if(alive!=0)throw new InvalidOperationException("Local resource measurements retained results.");
        var report=new{profile=LocalMap.AnalysisProfileVersion,completedUtc=DateTime.UtcNow,
            runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,mode=timings==null?"resources":"late-cancellation",timingReportSha256=timingFile==null?null:BeatmapFingerprint.Compute(File.ReadAllText(timingFile)),completedLoadUsesLiveToken=true,contexts,samples,cancellations,retainedResults=alive,
            scope="Bounded actual file-source SelectedMapAnalyzer.Load; resource mode: three samples plus 25/100/300ms requests; late mode: no completed samples, requests at 25ms and 50%/90% prior median, capped at 5000ms and deduplicated; map/Info hashes, selection, feature mask and jump identity pinned against supplied coverage before/after each context; all completed outputs including cancellation races compared with baseline outside timed interval; filesystem I/O included, preflight reads may warm OS cache, not a cold-disk benchmark; process-wide sampled heap is a lower bound with actual max sampling gap, not exact peak; no game/history/coordinator/full-library run or latency threshold; cancellation observation stack and GC deltas do not prove the blocked inner stage or that a requested percentage reached a specific stage"};
        string folder=LocalArtifacts.PathFor(timings==null?"local-resource-measurements":"local-late-cancellation");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"report.json");File.WriteAllText(path,JsonConvert.SerializeObject(report,Formatting.Indented));
        Console.WriteLine("Local resource report completed.");
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void CheckContext(MapCase selected,SelectedMapRequest request,JToken expected)
    {
        string hash=BeatmapFingerprint.Compute(File.ReadAllText(request.BeatmapFile));
        string infoHash=BeatmapFingerprint.Compute(LocalMap.Info(selected.Folder).ToString(Formatting.None));
        var context=expected["analysisContext"]!;
        if(hash!=(string?)expected["mapSha256"]||infoHash!=(string?)context["infoSha256"]
            ||(int)request.Features!=(int?)context["features"]||request.JumpSettings!.CacheIdentity!=(string?)context["jump"]
            ||request.Characteristic!=(string?)context["Characteristic"]||request.Difficulty!=(string?)context["Difficulty"])
            throw new InvalidDataException("Local resource input differs from pinned analysis context.");
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Measure(SelectedMapRequest request,JToken expected,string source,int repetition,List<WeakReference> retained)
    {
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        using var cancellation=new CancellationTokenSource();
        using var probe=new AnalysisResourceMeasurements.HeapProbe();probe.Start();
        long baseline=GC.GetTotalMemory(false),allocated=GC.GetAllocatedBytesForCurrentThread();var timer=Stopwatch.StartNew();
        var result=SelectedMapAnalyzer.Load(request,cancellation.Token);timer.Stop();
        long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated,after=GC.GetTotalMemory(false);probe.Stop();
        ValidateResult(result,expected,source);
        retained.Add(new WeakReference(result));
        return new{source,repetition,milliseconds=timer.Elapsed.TotalMilliseconds,allocatedBytes=bytes,
            baselineHeapBytes=baseline,afterHeapBytes=after,observedMaxHeapBytes=Math.Max(Math.Max(baseline,after),probe.Maximum),
            sampleCount=probe.Samples,maxBetweenSamplesMilliseconds=probe.MaxGapTicks*1000d/Stopwatch.Frequency};
    }
    static void ValidateResult(SelectedMapAnalysis result,JToken expected,string source)
    {
        if(result.BeatmapSha256!=(string?)expected["mapSha256"]||result.Duration!=(float?)expected["analysisContext"]?["duration"]
            ||result.NoteError!=(string?)expected["noteError"]||result.SquatError!=(string?)expected["squatError"]
            ||result.DensityError!=(string?)expected["densityError"]||result.SquatCount!=(int?)expected["squats"]
            ||result.IndependentDensity!=(bool)expected["independentDensity"]!
            ||result.MedianLeft!=(double?)expected["medianLeft"]&&result.NoteError==null
            ||result.MedianRight!=(double?)expected["medianRight"]&&result.NoteError==null)
            throw new InvalidDataException("Measured result differs from coverage snapshot: "+source);
        if(result.NoteError==null)
        {
            var r=result.Corrected;
            var metrics=new{leftSwings=r.LeftBins.Sum(),rightSwings=r.RightBins.Sum(),r.LeftAverage,r.RightAverage,r.TotalAverage,r.LeftPeak,r.RightPeak,r.TotalPeak,r.FirstLeft,r.FirstRight,windows=r.LeftBins.Length,segments=r.Segments.Length};
            if(!JToken.DeepEquals(JToken.Parse(JsonConvert.SerializeObject(metrics)),expected["metrics"]))
                throw new InvalidDataException("Measured note metrics changed: "+source);
        }
        if(expected["densitySha256"]?.Type==JTokenType.String
            &&BeatmapFingerprint.Compute(JsonConvert.SerializeObject(result.Corrected.Segments))!=(string?)expected["densitySha256"])
            throw new InvalidDataException("Measured density changed: "+source);
    }
}
