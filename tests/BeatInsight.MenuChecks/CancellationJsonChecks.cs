using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using BeatInsight.Formats;

internal static class CancellationJsonChecks
{
    internal static async Task RunCoordinatorAsync(Action<bool,string> check)
    {
        var method=typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.CancellationJson")!
            .GetMethod("Read",BindingFlags.Static|BindingFlags.NonPublic)!;
        var read=(Func<TextReader,CancellationToken,JObject>)method.CreateDelegate(typeof(Func<TextReader,CancellationToken,JObject>));
        var replacement=new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready=new System.Collections.Concurrent.ConcurrentQueue<string>();
        BeatInsight.Core.SelectionCoordinator<string,string>? coordinator=null;
        int oldCharacters=0;
        coordinator=new((request,token)=>request=="new"?Task.FromResult("new-result"):Task.Run(()=> {
            using var source=new CancelDuringRead("{\"payload\":\""+new string('x',50000)+"\"}",
                ()=>replacement.SetResult(coordinator!.SelectAsync("new")),8);
            try{read(source,token);return "old-result";}
            finally{oldCharacters=source.Characters;}
        },token),action=>{action();return Task.CompletedTask;});
        using(coordinator)
        {
            coordinator.Changed+=state=>{if(state.Status==BeatInsight.Core.SelectionStatus.Ready)ready.Enqueue(state.Request!);};
            var first=coordinator.SelectAsync("old");
            var next=await replacement.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.WhenAll(first,next).WaitAsync(TimeSpan.FromSeconds(10));
            check(coordinator.Current.Result=="new-result"&&ready.SequenceEqual(new[]{"new"}),"New selection interrupts parsing and publishes only the replacement");
            check(oldCharacters<50000,"Canceled parser releases the worker before reading the full old document");
        }
    }
    internal static void Run(Action<bool,string> check)
    {
        var method=typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.CancellationJson")!
            .GetMethod("Read",BindingFlags.Static|BindingFlags.NonPublic)!;
        var read=(Func<TextReader,CancellationToken,JObject>)method.CreateDelegate(typeof(Func<TextReader,CancellationToken,JObject>));
        using var live=new CancellationTokenSource();
        foreach(string json in new[]{"{}","/* before */ {\"a\":1} /* after */", "{\"a\":1,\"a\":2}",
            "{\"date\":\"2026-11-27T12:34:56Z\",\"number\":1.25,\"nil\":null}",
            "{\n\"array\":[true,false,{\"nested\":\"value\"}]\n}","{} {}","[]","null","{", "{\"a\":1} invalid",
            "{\"x\":NaN}","{\"x\":Infinity}"})
        {
            JObject? expected=null,actual=null;Exception? expectedError=null,actualError=null;
            try{expected=JObject.Parse(json);}catch(Exception error){expectedError=error;}
            using var source=new StringReader(json);
            try{actual=read(source,live.Token);}catch(Exception error){actualError=error;}
            check(expectedError?.GetType()==actualError?.GetType(),"Cancelable JSON preserves parser acceptance/error type");
            if(expected!=null)
            {
                check(JToken.DeepEquals(expected,actual),"Cancelable JSON preserves values/types and duplicate handling");
                var before=expected.DescendantsAndSelf().Select(Line).ToArray();
                var after=actual!.DescendantsAndSelf().Select(Line).ToArray();
                check(before.SequenceEqual(after),"Cancelable JSON preserves source line information");
            }
        }
        foreach(string json in new[]{"{\"payload\":\""+new string('x',50000)+"\"}",
            "{\"notes\":["+string.Join(",",Enumerable.Repeat("{\"b\":1,\"c\":0}",5000))+"]}",
            "{}"+new string(' ',50000),"/*"+new string('x',50000)+"*/{}"})
        {
            using var cancellation=new CancellationTokenSource();
            using var source=new CancelDuringRead(json,cancellation,8);
            bool canceled=false;
            try{read(source,cancellation.Token);}catch(OperationCanceledException error){canceled=error.CancellationToken==cancellation.Token;}
            check(canceled&&source.Reads==8&&source.Characters<json.Length,"JSON cancellation interrupts buffered reads, including strings/comments/trailing content");
        }
        using(var canceled=new CancellationTokenSource())
        {
            canceled.Cancel();using var source=new CancelDuringRead("{}",canceled,100);
            bool stopped=false;try{read(source,canceled.Token);}catch(OperationCanceledException){stopped=true;}
            check(stopped&&source.Reads==0,"Pre-canceled JSON does not read the source");
            stopped=false;
            try{LocalMap.LoadDocuments(new MapDocuments("{","{"),"Standard","Expert",BeatInsight.Core.AnalysisFeatures.FirstNotes,false,null,canceled.Token);}
            catch(OperationCanceledException){stopped=true;}
            check(stopped,"Pre-canceled document load stops before parsing malformed input");
            stopped=false;
            try{LocalMap.Load(new MapCase(),BeatInsight.Core.AnalysisFeatures.FirstNotes,false,null,canceled.Token);}
            catch(OperationCanceledException){stopped=true;}
            check(stopped,"Pre-canceled file load stops before filesystem access");
        }
        var scopeMethod=typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleMetadataScope")!
            .GetMethod("ActiveProperties",BindingFlags.Static|BindingFlags.NonPublic)!;
        var scope=(Func<JObject,int,CancellationToken,IEnumerable<JProperty>>)scopeMethod.CreateDelegate(typeof(Func<JObject,int,CancellationToken,IEnumerable<JProperty>>));
        var metadata=new JObject();for(int i=0;i<10000;i++)metadata["value"+i]=i;
        using var metadataCancellation=new CancellationTokenSource();
        using var walker=scope(metadata,3,metadataCancellation.Token).GetEnumerator();
        check(walker.MoveNext(),"Cancelable metadata traversal yields properties");
        metadataCancellation.Cancel();int visited=1;bool interrupted=false;
        try{while(walker.MoveNext())visited++;}catch(OperationCanceledException){interrupted=true;}
        check(interrupted&&visited<256,"Canceled metadata traversal stops before scanning the document");
        var wallMethod=typeof(BeatInsight.WallAlert.WallAlertAdapter).Assembly.GetType("BeatInsight.Internal.CancellationJson")!
            .GetMethod("Read",BindingFlags.Static|BindingFlags.NonPublic)!;
        var wallRead=(Func<TextReader,CancellationToken,JObject>)wallMethod.CreateDelegate(typeof(Func<TextReader,CancellationToken,JObject>));
        foreach(string json in new[]{"{}","/* comment */ {\"obstacles\":[],\"payload\":\""+new string('x',50000)+"\"}","{} {}"})
        {
            Exception? expected=null,actual=null;JObject? result=null;
            try{JObject.Parse(json);}catch(Exception e){expected=e;}
            try{using var source=new StringReader(json);result=wallRead(source,live.Token);}catch(Exception e){actual=e;}
            check(expected?.GetType()==actual?.GetType()&&(expected!=null||JToken.DeepEquals(result,JObject.Parse(json))),"Wall parser shares JSON values/error semantics");
        }
        using(var cancel=new CancellationTokenSource())
        {
            using var source=new CancelDuringRead("{\"payload\":\""+new string('x',50000)+"\"}",cancel,8);
            bool canceled=false;
            try{wallRead(source,cancel.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            check(canceled&&source.Reads==8&&source.Characters<50000,"Wall JSON parsing interrupts inside buffered input");
        }
        foreach(int mode in new[]{0,1,2})
        {
            string json="""{"version":"3.3.0","obstacles":[{"b":1,"x":1,"y":2,"w":2,"h":3,"d":1}]}""";
            int expected=BeatInsight.WallAlert.WallAlertAdapter.Count(json,120,mode==1,mode==2);
            check(expected==1&&BeatInsight.WallAlert.WallAlertAdapter.CountCancelable(json,120,live.Token,mode==1,mode==2)==expected,"Cancelable squat count preserves ordinary/Mapping/Noodle result: "+mode);
            using var cancel=new CancellationTokenSource();cancel.Cancel();bool canceled=false;
            try{BeatInsight.WallAlert.WallAlertAdapter.CountCancelable("{",120,cancel.Token,mode==1,mode==2);}
            catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            check(canceled,"Canceled squat count exits before malformed JSON: "+mode);
        }
        foreach(int cancelAt in new[]{0,2})foreach(bool noodle in new[]{false,true})
        {
            using var cancel=new CancellationTokenSource();bool canceled=false;
            try
            {
                if(noodle)
                {
                    var walls=Enumerable.Range(0,3).Select(i=>new BeatInsight.WallAlert.NoodleWallSnapshot(i,i,i+1,new BeatInsight.WallAlert.NoodleWallShape(1,2,2,3))).ToArray();
                    BeatInsight.WallAlert.NoodleWallAnalysis.BuildCancelable(new CancelList<BeatInsight.WallAlert.NoodleWallSnapshot>(walls,cancelAt,cancel.Cancel),float.NegativeInfinity,cancel.Token);
                }
                else
                {
                    var walls=Enumerable.Range(0,3).Select(i=>new BeatInsight.WallAlert.SquatWallData(i,i,i+1,1,2,2,3)).ToArray();
                    BeatInsight.WallAlert.MappingSquatSchedule.BuildCancelable(new CancelList<BeatInsight.WallAlert.SquatWallData>(walls,cancelAt,cancel.Cancel),float.NegativeInfinity,cancel.Token);
                }
            }
            catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            check(canceled,"Wall schedule observes cancellation from first/last input wall: "+noodle+"/"+cancelAt);
        }
    }
    static (int,int) Line(JToken token)
    {var info=(IJsonLineInfo)token;return(info.LineNumber,info.LinePosition);}

    sealed class CancelList<T> : IReadOnlyList<T>
    {
        readonly T[] values;readonly int cancelAt;readonly Action cancel;
        internal CancelList(T[] values,int cancelAt,Action cancel){this.values=values;this.cancelAt=cancelAt;this.cancel=cancel;}
        public int Count=>values.Length;
        public T this[int index]{get{if(index==cancelAt)cancel();return values[index];}}
        public IEnumerator<T> GetEnumerator(){for(int i=0;i<Count;i++)yield return this[i];}
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }

    sealed class CancelDuringRead : StringReader
    {
        readonly Action interrupt;readonly int cancelAt;
        internal int Reads {get;private set;}
        internal int Characters {get;private set;}
        internal CancelDuringRead(string json,CancellationTokenSource cancellation,int cancelAt):base(json)
        {interrupt=cancellation.Cancel;this.cancelAt=cancelAt;}
        internal CancelDuringRead(string json,Action interrupt,int cancelAt):base(json)
        {this.interrupt=interrupt;this.cancelAt=cancelAt;}
        public override int Read(char[] buffer,int index,int count)
        {
            int read=base.Read(buffer,index,Math.Min(count,31));Characters+=read;
            if(++Reads==cancelAt)interrupt();return read;
        }
    }
}
