using System.Reflection;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

internal static class IsolationCancellationChecks
{
    delegate bool Rotation(JObject root,int major,string characteristic,out HashSet<string> affected,CancellationToken token);
    internal static void Run(Action<bool,string> check)
    {
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        var type=typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleIsolatedVisualTracks")!;
        var read=(Func<JObject,int,bool,IEnumerable<JToken>,CancellationToken,HashSet<string>>)type.GetMethod("ReadProjectedCancelable",flags)!
            .CreateDelegate(typeof(Func<JObject,int,bool,IEnumerable<JToken>,CancellationToken,HashSet<string>>));
        var rotate=(Rotation)typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleNominalTrackRotation")!
            .GetMethod("ProjectCancelable",flags)!.CreateDelegate(typeof(Rotation));
        var clone=(Func<IEnumerable<JToken>,CancellationToken,JArray>)typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleNominalTrackRotation")!
            .GetMethod("CloneEvents",flags)!.CreateDelegate(typeof(Func<IEnumerable<JToken>,CancellationToken,JArray>));
        foreach(bool end in new[]{false,true})
        {
            using var cancel=new CancellationTokenSource();bool disposed=false,canceled=false;int supplied=0;
            var item=JObject.Parse("""{"b":0,"t":"AnimateTrack","d":{"track":"notes","localRotation":[0,45,0]}}""");
            string unchanged=item.ToString();
            IEnumerable<JToken> Entries()
            {
                try{ supplied++;yield return item;cancel.Cancel();if(end)yield break;supplied++;yield return item; }
                finally{disposed=true;}
            }
            try{clone(Entries(),cancel.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            check(canceled&&disposed&&supplied==(end?1:2),"Rotation event cloning cancellation between entries/at enumeration end: "+end);
            check(item.ToString()==unchanged&&item.Parent==null,"Canceled event cloning preserves source ownership: "+end);
        }
        var original=JArray.Parse("""[{"b":0,"t":"AnimateTrack","d":{"track":"notes","localRotation":[0,45,0]}},null,7]""");
        var copied=clone(original,default);
        check(JToken.DeepEquals(original,copied),"Incremental event cloning preserves all token shapes");
        copied[0]!["d"]!["track"]="changed";
        check((string?)original[0]!["d"]!["track"]=="notes","Incremental event cloning isolates nested edits");
        foreach(int index in new[]{0,127})
        {
            using var cancel=new CancellationTokenSource();var probe=new CancelValue(cancel.Cancel);
            var frames=new JArray(Enumerable.Range(0,128).Select(i=>new JArray(0,0,0,i/127d)));
            frames[index]![0]=probe;
            var item=new JObject{["d"]=new JObject{["localRotation"]=frames}};
            string beforeClone=item.ToString();probe.Armed=true;bool canceled=false;
            try{clone(new[]{item},cancel.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            probe.Armed=false;
            check(canceled&&probe.Reads>0,"Cancellation inside first/last frame of a single large event: "+index);
            check(item.ToString()==beforeClone&&item.Parent==null,"Canceled nested clone preserves original event: "+index);
        }
        var annotated=JArray.Parse("[{\"value\":[1,2]}]");var marker=new object();
        annotated[0]!.AddAnnotation(marker);((JObject)annotated[0]!).Property("value")!.AddAnnotation(marker);
        var annotatedCopy=clone(annotated,default);
        check(annotatedCopy[0]!.Annotations<object>().Any(a=>ReferenceEquals(a,marker))
            &&((JObject)annotatedCopy[0]!).Property("value")!.Annotations<object>().Any(a=>ReferenceEquals(a,marker)),"Container/property annotations survive cancellable cloning");
        var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":1,"x":0,"y":0,"c":0,"d":1,"customData":{"track":"notes"}}],"customData":{"customEvents":[]}}""");
        string before=root.ToString();
        foreach(bool cancelAtEnd in new[]{false,true})
        {
            using var cancel=new CancellationTokenSource();int supplied=0;bool disposed=false,canceled=false;
            IEnumerable<JToken> Events()
            {
                try
                {
                    supplied++;yield return JObject.Parse("""{"b":0,"t":"AnimateTrack","d":{"track":"notes","dissolve":[[1,0],[1,1]]}}""");
                    cancel.Cancel();
                    if(cancelAtEnd)yield break;
                    supplied++;yield return new JObject();
                    supplied++;yield return new JObject();
                }
                finally{disposed=true;}
            }
            try{read(root,3,true,Events(),cancel.Token);}
            catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            check(canceled&&disposed&&supplied==(cancelAtEnd?1:2),"Isolation cancellation escapes rejection handling and disposes projected enumeration: "+cancelAtEnd);
            check(root.ToString()==before,"Canceled isolation leaves the source unchanged: "+cancelAtEnd);
        }
        using var early=new CancellationTokenSource();early.Cancel();bool enumerated=false;
        IEnumerable<JToken> Unexpected(){enumerated=true;yield return new JObject();}
        bool earlyCanceled=false;
        try{read(root,3,true,Unexpected(),early.Token);}catch(OperationCanceledException e)when(e.CancellationToken==early.Token){earlyCanceled=true;}
        check(earlyCanceled&&!enumerated,"Pre-canceled isolation does not enumerate projected events");
        bool rotationCanceled=false;
        try{rotate(root,3,"Standard",out _,early.Token);}catch(OperationCanceledException e)when(e.CancellationToken==early.Token){rotationCanceled=true;}
        check(rotationCanceled&&root.ToString()==before,"Pre-canceled rotation exits before clone or input mutation");
    }

    sealed class CancelValue : JValue
    {
        readonly Action cancel;internal bool Armed;internal int Reads;
        internal CancelValue(Action cancel):base(.25d){this.cancel=cancel;}
        public override JTokenType Type{get{if(Armed){Reads++;cancel();}return base.Type;}}
    }
}
