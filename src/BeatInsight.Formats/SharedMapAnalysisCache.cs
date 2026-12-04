using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BeatInsight.Core;

namespace BeatInsight.Formats;

// The game captures source documents before calling this cache. Only the worker
// that owns a flight parses them. Completed entries retain hashes and projections.
public sealed class SharedMapAnalysisCache
{
    const int EntryLimit=8;
    const long ByteLimit=2*1024*1024;
    readonly object sync=new object();
    readonly SemaphoreSlim worker=new SemaphoreSlim(1);
    readonly Dictionary<Key,Flight> running=new Dictionary<Key,Flight>();
    readonly Dictionary<Key,LinkedListNode<Entry>> completed=new Dictionary<Key,LinkedListNode<Entry>>();
    readonly LinkedList<Entry> recent=new LinkedList<Entry>();
    long retainedBytes;
    long computations,joins;
    internal long Computations=>Interlocked.Read(ref computations);
    internal long Joins=>Interlocked.Read(ref joins);

    readonly struct Key : IEquatable<Key>
    {
        readonly (string LevelId,string Characteristic,string Difficulty,int Rank,
            AnalysisFeatures Features,string? Jump,bool Preserve,LegacyV2TimingPolicy Timing) selection;
        readonly (string Info,string Beatmap,string? Audio,string File,float? Duration) source;
        internal readonly int Segments;

        internal Key(SelectedMapRequest request,AnalysisFeatures features,int segments,
            string info,string beatmap,string? audio,string file,float? duration)
            :this(request,features,segments,(info,beatmap,audio,file,duration)) {}

        Key(SelectedMapRequest request,AnalysisFeatures features,int segments,
            (string Info,string Beatmap,string? Audio,string File,float? Duration) source)
        {
            bool squats=(features&AnalysisFeatures.Squats)!=0;
            selection=(request.LevelId,request.Characteristic,request.Difficulty,request.DifficultyRank,
                features,squats?request.JumpSettings?.CacheIdentity:null,squats&&request.PreserveExtendedWallLayers,request.TimingPolicy);
            this.source=source;
            Segments=segments;
        }

        internal Key ForDensity(SelectedMapRequest request,int segments)=>new Key(request,AnalysisFeatures.Density,segments,source);
        public bool Equals(Key other)=>selection.Equals(other.selection)&&source.Equals(other.source)&&Segments==other.Segments;
        public override bool Equals(object? other)=>other is Key key&&Equals(key);
        public override int GetHashCode()=>HashCode.Combine(selection,source,Segments);
    }
    sealed class Flight
    {
        internal readonly CancellationTokenSource Cancellation=new CancellationTokenSource();
        internal Task<Entry> Task=null!;
        internal int Clients;
    }
    sealed class Entry
    {
        internal Key Key;
        internal SelectedMapAnalysis Result=null!;
        internal SelectedMapAnalyzer.HistoryProjection History=null!;
        internal long Bytes=>2048L+2L*(Result.MapKey.Length+Result.MapVersion.Length+
            (Result.NoteError?.Length??0)+(Result.DensityError?.Length??0)+(Result.SquatError?.Length??0))+4L*((History.LegacyTimes?.Length??0)+Result.Corrected.LeftBins.Length+
            Result.Corrected.RightBins.Length+Result.Corrected.Segments.Length)+
            64L*Result.Corrected.Colors.Length+96L*(Result.SwingSegments?.Length??0);
    }

    public async Task<SelectedMapAnalysis> AnalyzeAsync(SelectedMapRequest request,int segmentCount,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(request.UnavailableReason!=null)throw new NotSupportedException(request.UnavailableReason);
        if(segmentCount<0||segmentCount>360)throw new ArgumentOutOfRangeException(nameof(segmentCount));
        var documents=request.Documents??throw new ArgumentException("Captured map documents are required.",nameof(request));
        if((request.Features&AnalysisFeatures.Reference)!=0)
        {
            // Reference output includes a history-dependent series.
            await worker.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return segmentCount==0?await SelectedMapAnalyzer.LoadAsync(request,token).ConfigureAwait(false)
                    :await SelectedMapAnalyzer.LoadSegmentedAsync(request,segmentCount,token).ConfigureAwait(false);
            }
            finally {worker.Release();}
        }

        var key=await Task.Run(()=>MakeKey(request,documents,segmentCount,token),token).ConfigureAwait(false);
        Entry? hit=null;
        Flight? flight=null;
        lock(sync)
        {
            token.ThrowIfCancellationRequested();
            if(completed.TryGetValue(key,out var node))
            {
                recent.Remove(node);recent.AddFirst(node);
                hit=node.Value;
            }
            else if(running.TryGetValue(key,out flight))
            {
                flight.Clients++;
                Interlocked.Increment(ref joins);
            }
            else
            {
                var created=new Flight {Clients=1};
                running.Add(key,created);
                created.Task=Task.Run(()=>CalculateAsync(key,request,segmentCount,created));
                _=created.Task.ContinueWith(task=>{_=task.Exception;},CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
                flight=created;
            }
        }

        Entry entry;
        if(hit!=null)entry=hit;
        else
        {
            try {entry=await WaitAsync(flight!.Task,token).ConfigureAwait(false);}
            finally
            {
                bool cancel=false;
                lock(sync)
                {
                    if(--flight!.Clients==0&&running.TryGetValue(key,out var active)&&ReferenceEquals(active,flight))
                        cancel=running.Remove(key);
                }
                if(cancel)Cancel(flight!);
            }
        }

        return await Task.Run(()=>
        {
            token.ThrowIfCancellationRequested();
            var output=entry.Result.CopyStatic();
            SelectedMapAnalyzer.AttachHistory(request,output,entry.History,token);
            return output;
        },token).ConfigureAwait(false);
    }

    static Key MakeKey(SelectedMapRequest request,MapDocuments documents,int segmentCount,CancellationToken token)
        => new Key(request,request.Features,segmentCount,BeatmapFingerprint.ComputeText(documents.InfoJson,token),
            BeatmapFingerprint.ComputeText(documents.BeatmapJson,token),
            documents.AudioJson==null?null:BeatmapFingerprint.ComputeText(documents.AudioJson,token),
            documents.File,documents.DurationSeconds);

    async Task<Entry> CalculateAsync(Key key,SelectedMapRequest request,int segmentCount,Flight flight)
    {
        var token=flight.Cancellation.Token;
        bool entered=false;
        try
        {
            await worker.WaitAsync(token).ConfigureAwait(false);entered=true;
            Interlocked.Increment(ref computations);
            var history=new SelectedMapAnalyzer.HistoryProjection();
            var result=SelectedMapAnalyzer.LoadStatic(request,segmentCount,history,token);
            var entry=new Entry {Key=key,Result=result,History=history};
            lock(sync)
            {
                token.ThrowIfCancellationRequested();
                if(running.TryGetValue(key,out var active)&&ReferenceEquals(active,flight))
                {
                    Store(entry);
                    if(history.ShareOrdinaryDensity&&(segmentCount==0||segmentCount==90))
                    {
                        if(segmentCount!=0||request.Features!=AnalysisFeatures.Density)
                            StoreOrdinaryDensity(key,request,result,0);
                        if(segmentCount!=90||request.Features!=AnalysisFeatures.Density)
                            StoreOrdinaryDensity(key,request,result,90);
                    }
                }
            }
            return entry;
        }
        finally
        {
            if(entered)worker.Release();
            lock(sync)
            {
                if(running.TryGetValue(key,out var active)&&ReferenceEquals(active,flight))running.Remove(key);
            }
            lock(flight)flight.Cancellation.Dispose();
        }
    }

    void StoreOrdinaryDensity(Key key,SelectedMapRequest request,SelectedMapAnalysis result,int segmentCount)
    {
        var densityKey=key.ForDensity(request,segmentCount);
        if(completed.ContainsKey(densityKey)||running.ContainsKey(densityKey))return;
        // The ordinary prepared note stream is independent of the menu's other
        // metrics. Extension-specific admission and projection stay separate.
        Store(new Entry {Key=densityKey,History=new SelectedMapAnalyzer.HistoryProjection(),Result=new SelectedMapAnalysis {
            Features=AnalysisFeatures.Density,TimingPolicy=result.TimingPolicy,MapKey=result.MapKey,
            MapVersion=result.MapVersion,Duration=result.Duration,
            Corrected=new AnalysisResult {Segments=result.Corrected.Segments,
                Colors=segmentCount==0?Array.ConvertAll(result.Corrected.Segments,CompatibleAnalysis.Color):Array.Empty<float[]>()}
        }});
    }

    void Store(Entry entry)
    {
        if(entry.Bytes>ByteLimit)return;
        if(completed.TryGetValue(entry.Key,out var previous))Remove(previous);
        while(completed.Count>=EntryLimit||retainedBytes+entry.Bytes>ByteLimit)Remove(recent.Last!);
        completed.Add(entry.Key,recent.AddFirst(entry));
        retainedBytes+=entry.Bytes;
    }

    void Remove(LinkedListNode<Entry> node)
    {
        completed.Remove(node.Value.Key);recent.Remove(node);retainedBytes-=node.Value.Bytes;
    }

    public void Clear()
    {
        List<Flight> discarded;
        lock(sync)
        {
            completed.Clear();recent.Clear();retainedBytes=0;
            discarded=new List<Flight>(running.Values);
            running.Clear();
        }
        foreach(var flight in discarded)Cancel(flight);
    }

    static void Cancel(Flight flight)
    {
        lock(flight)
        {
            try {flight.Cancellation.Cancel();}
            catch(ObjectDisposedException) { /* The worker finished before cancellation. */ }
        }
    }

    static async Task<T> WaitAsync<T>(Task<T> task,CancellationToken token)
    {
        if(!task.IsCompleted&&token.CanBeCanceled)
        {
            var canceled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration=token.Register(()=>canceled.TrySetResult(true));
            await Task.WhenAny(task,canceled.Task).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return await task.ConfigureAwait(false);
    }
}
