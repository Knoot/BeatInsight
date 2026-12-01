using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BeatInsight.Core;
using BeatInsight.Formats;
using BeatInsight.Tooling;

// Isolated production entry points, not an instrumented trace of a full fallback.
internal static class FallbackCancellationMeasurements
{
    internal static void Run()
    {
        var request=AnalysisResourceFixtures.Create(10000,"shared-player");
        var retained=new List<WeakReference>();var samples=new List<object>();
        foreach(var stage in new[]{("full-refusal",new MenuVisibility().Features,true),
            ("walls-identity",AnalysisFeatures.Squats|AnalysisFeatures.OwnDeaths,true),
            ("independent-density",AnalysisFeatures.Density,false),
            ("identity-only-control",AnalysisFeatures.OwnDeaths,true)})
        {
            // Warm and verify each successful/refusal route before racing cancellation.
            samples.Add(Measure(request,stage.Item1,stage.Item2,stage.Item3,null,retained));
            foreach(int delay in new[]{0,2,10,30,75,150,300})
                samples.Add(Measure(request,stage.Item1,stage.Item2,stage.Item3,delay,retained));
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        int alive=retained.Count(w=>w.IsAlive);
        if(alive!=0)throw new InvalidOperationException("Cancellation measurements retained completed maps.");
        var report=new{profile=LocalMap.AnalysisProfileVersion,completedUtc=DateTime.UtcNow,
            runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            samples,retainedMaps=alive,
            scope="10000-note immutable shared-player documents; isolated LocalMap.LoadDocuments masks, one uncanceled warm control plus seven requested cancellation delays per mask; actual request timestamps from worker entry, no timing pass threshold; successful results and typed refusals validated; no exact inner-stage attribution, full coordinator trace, peak heap or game execution"};
        string folder=LocalArtifacts.PathFor("fallback-cancellation-measurements");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"report.json");File.WriteAllText(path,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(File.ReadAllText(path));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Measure(SelectedMapRequest request,string stage,AnalysisFeatures features,bool walls,int? delay,List<WeakReference> retained)
    {
        using var cancellation=new CancellationTokenSource();using var started=new ManualResetEventSlim();
        long start=0,stop=0,requested=0;string outcome="";Exception? error=null;WeakReference? reference=null;
        var worker=new Thread(()=>
        {
            start=Stopwatch.GetTimestamp();started.Set();
            try
            {
                var map=LocalMap.LoadDocuments(request.Documents!,request.Characteristic,request.Difficulty,features,walls,null,cancellation.Token);
                if(stage=="full-refusal"||map.Input.Duration<=0||map.Input.Notes.Length!=(stage=="independent-density"?10000:0))
                    throw new InvalidOperationException("Unexpected isolated cancellation result.");
                reference=new WeakReference(map);outcome="loaded";
            }
            catch(OperationCanceledException e)when(e.CancellationToken==cancellation.Token){outcome="canceled";}
            catch(NotSupportedException e)when(stage=="full-refusal"&&e.GetType().Name=="NoteContextUnavailableException"){outcome="typed-refusal";}
            catch(Exception e){error=e;}
            finally{stop=Stopwatch.GetTimestamp();}
        }){IsBackground=true,Name="fallback-cancellation-measurement"};
        worker.Start();
        if(!started.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Isolated analysis worker did not start.");
        if(delay.HasValue)
        {
            if(delay.Value>0)Thread.Sleep(delay.Value);
            requested=Stopwatch.GetTimestamp();cancellation.Cancel();
        }
        if(!worker.Join(TimeSpan.FromSeconds(30)))throw new TimeoutException("Isolated analysis did not finish within the measurement limit.");
        if(error!=null)throw new InvalidOperationException("Isolated cancellation measurement failed.",error);
        if(reference!=null)retained.Add(reference);
        if(!delay.HasValue&&outcome=="canceled")throw new InvalidOperationException("Uncanceled control was canceled.");
        return new{stage,features=(int)features,includeSwingWindowWalls=walls,requestedDelayMilliseconds=delay,
            actualDelayMilliseconds=delay.HasValue?(double?)Milliseconds(requested-start):null,outcome,
            status=!delay.HasValue?"control":outcome=="canceled"?"canceled":stop<=requested?"completed-before-request":"completed-after-request",
            workerMilliseconds=Milliseconds(stop-start),returnAfterRequestMilliseconds=delay.HasValue?(double?)(stop<=requested?0:Milliseconds(stop-requested)):null};
    }
    static double Milliseconds(long ticks)=>ticks*1000d/Stopwatch.Frequency;
}
