using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BeatInsight.Core;
using BeatInsight.Formats;
using BeatInsight.Tooling;
using Newtonsoft.Json.Linq;

// Explicit bounded process-local observations; sampled heap is not an exact peak.
internal static class AnalysisResourceMeasurements
{
    internal static void Run()
    {
        var samples=new List<object>();var cancellations=new List<object>();var retained=new List<WeakReference>();
        foreach(int count in new[]{1000,10000})foreach(string kind in new[]{"plain","shared-scale","shared-player","shared-rotation"})
        {
            var request=AnalysisResourceFixtures.Create(count,kind);
            for(int repetition=0;repetition<3;repetition++)samples.Add(Measure(request,count,kind,repetition,retained));
            if(count==10000)foreach(int delay in new[]{0,2,10,30,75,150,300})cancellations.Add(Cancel(request,kind,delay,retained));
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(w=>w.IsAlive);if(alive!=0)throw new InvalidOperationException("Resource measurements retained completed results.");
        var report=new{profile=LocalMap.AnalysisProfileVersion,completedUtc=DateTime.UtcNow,
            runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            architecture=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),serverGc=System.Runtime.GCSettings.IsServerGC,
            samples,cancellations,retainedResults=alive,
            scope="SelectedMapAnalyzer.Load with immutable synthetic documents, full menu features, no histories/game/Unity/filesystem source or coordinator queue; process-wide GC.GetTotalMemory(false) with requested 1ms sleep and actual max sampling gap reported is an observed lower bound on peak, not exact live heap; source documents exist before baseline GC; sampler and GC affect measurements; cancellation delay begins at worker entry, actual request/return timestamps recorded, no timing pass threshold or stage coverage guarantee"};
        string folder=LocalArtifacts.PathFor("analysis-resource-measurements");Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"report.json");File.WriteAllText(file,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(File.ReadAllText(file));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Measure(SelectedMapRequest request,int notes,string kind,int repetition,List<WeakReference> retained)
    {
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        using var probe=new HeapProbe();probe.Start();
        long baseline=GC.GetTotalMemory(false),allocated=GC.GetAllocatedBytesForCurrentThread();var timer=Stopwatch.StartNew();
        var result=SelectedMapAnalyzer.Load(request);timer.Stop();
        long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated,after=GC.GetTotalMemory(false);
        probe.Stop();
        if(result.BeatmapSha256.Length!=64||result.Duration<=0)throw new InvalidOperationException("Invalid measured result.");
        if(result.SquatCount!=0||result.Corrected.Segments.Length==0||
            (kind=="shared-player"?result.NoteError==null||!result.IndependentDensity:result.NoteError!=null))
            throw new InvalidOperationException("Synthetic resource fixture missed its expected full/partial analysis path.");
        retained.Add(new WeakReference(result));
        return new{notes,kind,repetition,milliseconds=timer.Elapsed.TotalMilliseconds,allocatedBytes=bytes,
            baselineHeapBytes=baseline,afterHeapBytes=after,observedMaxHeapBytes=Math.Max(Math.Max(baseline,after),probe.Maximum),
            sampleCount=probe.Samples,maxBetweenSamplesMilliseconds=Milliseconds(probe.MaxGapTicks),result.NoteError,result.SquatError,result.IndependentDensity};
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static object Cancel(SelectedMapRequest request,string kind,int delay,List<WeakReference> retained,Action<SelectedMapAnalysis>? validate=null)
    {
        using var cancellation=new CancellationTokenSource();using var started=new ManualResetEventSlim();
        long start=0,stop=0,requested=0;bool canceled=false;Exception? error=null;SelectedMapAnalysis? completedResult=null;
        OperationCanceledException? observed=null;
        long pauseAtRequest=0,pauseAtStop=0;int[]? collectionsAtRequest=null,collectionsAtStop=null;
        var worker=new Thread(()=>
        {
            start=Stopwatch.GetTimestamp();started.Set();
            try{completedResult=SelectedMapAnalyzer.Load(request,cancellation.Token);}
            catch(OperationCanceledException e)when(e.CancellationToken==cancellation.Token){canceled=true;observed=e;}
            catch(Exception e){error=e;}
            finally
            {
                stop=Stopwatch.GetTimestamp();
                pauseAtStop=GC.GetTotalPauseDuration().Ticks;collectionsAtStop=Collections();
            }
        }){IsBackground=true,Name="analysis-cancellation-measurement"};
        worker.Start();
        if(!started.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Analysis worker did not start.");
        if(delay>0)Thread.Sleep(delay);
        pauseAtRequest=GC.GetTotalPauseDuration().Ticks;collectionsAtRequest=Collections();
        requested=Stopwatch.GetTimestamp();cancellation.Cancel();
        if(!worker.Join(TimeSpan.FromSeconds(30)))throw new TimeoutException("Canceled analysis did not return within the measurement limit.");
        if(error!=null)throw new InvalidOperationException("Measured analysis failed.",error);
        if(completedResult!=null){validate?.Invoke(completedResult);retained.Add(new WeakReference(completedResult));}
        return new{kind,requestedDelayMilliseconds=delay,actualDelayMilliseconds=Milliseconds(requested-start),
            status=canceled?"canceled":stop<=requested?"completed-before-request":"completed-after-request",
            workerMilliseconds=Milliseconds(stop-start),returnAfterRequestMilliseconds=stop<=requested?0:Milliseconds(stop-requested),
            cancellationObservedAt=observed?.StackTrace,
            processGcPauseMilliseconds=stop<=requested?(double?)null:TimeSpan.FromTicks(Math.Max(0,pauseAtStop-pauseAtRequest)).TotalMilliseconds,
            processCollections=stop<=requested?null:collectionsAtStop!.Select((n,i)=>n-collectionsAtRequest![i]).ToArray()};
    }
    static int[] Collections()=>new[]{GC.CollectionCount(0),GC.CollectionCount(1),GC.CollectionCount(2)};
    static double Milliseconds(long ticks)=>ticks*1000d/Stopwatch.Frequency;

    internal sealed class HeapProbe : IDisposable
    {
        readonly ManualResetEventSlim started=new();readonly Thread worker;int stopping;
        internal long Maximum,MaxGapTicks;internal int Samples;
        internal HeapProbe(){worker=new Thread(()=>{long previous=0;started.Set();while(Volatile.Read(ref stopping)==0){long now=Stopwatch.GetTimestamp();if(previous!=0)MaxGapTicks=Math.Max(MaxGapTicks,now-previous);previous=now;Maximum=Math.Max(Maximum,GC.GetTotalMemory(false));Samples++;Thread.Sleep(1);}}){IsBackground=true,Name="managed-heap-sampler"};}
        internal void Start(){worker.Start();if(!started.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Heap sampler did not start.");}
        internal void Stop(){Volatile.Write(ref stopping,1);if(!worker.Join(TimeSpan.FromSeconds(10)))throw new TimeoutException("Heap sampler did not stop.");}
        public void Dispose(){Stop();started.Dispose();}
    }

}
