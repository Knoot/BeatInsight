using System.Reflection;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

internal static class ValueCancellationChecks
{
    delegate bool ReadCurve(JToken? value,out NoodleVectorCurve? curve,CancellationToken token);
    delegate bool ReadNominal(JToken value,int major,JObject root,float bpm,bool notes,out HashSet<string> affected,CancellationToken token);
    internal static void Run(Action<bool,string> check)
    {
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        var curveRead=(ReadCurve)typeof(NoodleVectorCurve).GetMethod("TryReadCancelable",flags)!.CreateDelegate(typeof(ReadCurve));
        var validate=(Action<JToken,bool,CancellationToken>)typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleStaticProfile")!
            .GetMethod("ValidateTrackAssignmentCancelable",flags)!.CreateDelegate(typeof(Action<JToken,bool,CancellationToken>));
        foreach(int index in new[]{0,1})
        {
            using var cancellation=new CancellationTokenSource();
            var probe=new OnReadValue(0d,cancellation.Cancel);
            var points=JArray.Parse("[[0,0,0,0],[0,0,0,1]]");points[index]![0]=probe;
            string before=points.ToString();probe.Armed=true;bool canceled=false;NoodleVectorCurve? curve=null;
            try{curveRead(points,out curve,cancellation.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancellation.Token){canceled=true;}
            probe.Armed=false;
            check(canceled&&curve==null&&probe.Reads>0,"Vector cancellation during frame validation leaves no completed curve: "+index);
            check(before==points.ToString()&&NoodleVectorCurve.TryRead(points,out var control)&&control!.AlwaysZero,
                "Canceled vector input remains unchanged and readable without cancellation: "+index);
        }
        foreach(int index in new[]{0,1})
        {
            using var cancellation=new CancellationTokenSource();var probe=new OnReadValue("observed-track",cancellation.Cancel);
            var tracks=new JArray("track","other");tracks[index]=probe;string before=tracks.ToString();probe.Armed=true;bool canceled=false;
            try{validate(tracks,true,cancellation.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancellation.Token){canceled=true;}
            probe.Armed=false;
            check(canceled&&probe.Reads>0,"Track-name validation observes cancellation within first/last array member: "+index);
            validate(tracks,true,default);check(before==tracks.ToString(),"Canceled track array stays unchanged: "+index);
        }
        using var early=new CancellationTokenSource();early.Cancel();bool earlyCanceled=false;
        try{curveRead(new JArray(0,0,0),out _,early.Token);}catch(OperationCanceledException e)when(e.CancellationToken==early.Token){earlyCanceled=true;}
        check(earlyCanceled,"Pre-canceled constant vector exits before success");
        var isolation=typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleIsolatedVisualTracks")!;
        var color=(Func<JToken,CancellationToken,bool>)isolation.GetMethod("ColorPointsCancelable",flags)!
            .CreateDelegate(typeof(Func<JToken,CancellationToken,bool>));
        var opacity=(Func<JToken,CancellationToken,bool>)typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleVisualEvents")!
            .GetMethod("PointsCancelable",flags)!.CreateDelegate(typeof(Func<JToken,CancellationToken,bool>));
        var read=(Func<JObject,int,bool,bool,CancellationToken,HashSet<string>>)isolation.GetMethod("ReadCancelable",flags)!
            .CreateDelegate(typeof(Func<JObject,int,bool,bool,CancellationToken,HashSet<string>>));
        foreach(string channel in new[]{"color","dissolve","dissolveArrow"})foreach(int index in new[]{0,1,-1})foreach(bool integrated in new[]{false,true})
        {
            using var cancel=new CancellationTokenSource();var probe=new OnReadValue(.25d,cancel.Cancel);
            var points=channel=="color"?JArray.Parse("[[1,1,1,1,0],[1,1,1,1,1]]"):JArray.Parse("[[1,0],[1,1]]");
            if(index<0){points=channel=="color"?new JArray(1,1,1,1):new JArray(1);points[0]=probe;}
            else points[index]![0]=probe;
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":1,"x":0,"y":0,"c":0,"d":1,"customData":{"track":"notes"}}],"customData":{"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"notes"}}]}}""");
            root["customData"]!["customEvents"]![0]!["d"]![channel]=points;
            string before=root.ToString();probe.Armed=true;bool canceled=false;
            try{if(integrated)read(root,3,true,false,cancel.Token);else (channel=="color"?color:opacity)(points,cancel.Token);}
            catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            probe.Armed=false;
            check(canceled&&probe.Reads>0,"Visual value cancellation in direct/isolation path: "+channel+"/"+index+"/"+integrated);
            check(root.ToString()==before&&(channel=="color"?color:opacity)(points,default),
                "Canceled visual value stays unchanged and validates without cancellation: "+channel+"/"+index+"/"+integrated);
        }
        var nominal=(ReadNominal)typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleNominalTracks")!
            .GetMethod("TryReadCancelable",flags)!.CreateDelegate(typeof(ReadNominal));
        var eventRead=(Func<JToken,int,CancellationToken,bool>)typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleVisualEvents")!
            .GetMethod("IsVisualEvent",flags)!.CreateDelegate(typeof(Func<JToken,int,CancellationToken,bool>));
        foreach(string channel in new[]{"offsetPosition","dissolve"})foreach(int index in new[]{0,1})
        {
            using var cancel=new CancellationTokenSource();
            var probe=new OnReadValue(channel=="offsetPosition"?0d:.25d,cancel.Cancel);
            var points=channel=="offsetPosition"?JArray.Parse("[[1,0,0,0],[1,0,0,1]]"):JArray.Parse("[[1,0],[1,1]]");
            points[index]![0]=probe;
            var ev=new JObject{["b"]=0,["t"]="AnimateTrack",["d"]=new JObject{["track"]="notes",[channel]=points}};
            var events=new JArray(ev);var root=new JObject{["colorNotes"]=new JArray()};
            string before=events.ToString();probe.Armed=true;bool canceled=false;
            try{nominal(events,3,root,120,true,out _,cancel.Token);}
            catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            probe.Armed=false;
            check(canceled&&probe.Reads>0,"Nominal track reader observes in-frame cancellation: "+channel+"/"+index);
            check(events.ToString()==before,"Canceled nominal reader leaves source unchanged: "+channel+"/"+index);
            var control=JObject.Parse("""{"b":0,"t":"AnimateTrack","d":{"track":"notes","dissolve":[[1,0],[0,1]]}}""");
            check(eventRead(control,3,default)&&control.Parent==null,"Read-only visual event reader accepts detached input without attaching it");
        }
    }

    // An observed scalar triggers cancellation during JSON.NET value access;
    // no timers, worker races or replacement parsing implementation are involved.
    sealed class OnReadValue : JValue
    {
        readonly Action cancel;internal bool Armed;internal int Reads;
        internal OnReadValue(object value,Action cancel):base(value){this.cancel=cancel;}
        public override JTokenType Type{get{if(Armed){Reads++;cancel();}return base.Type;}}
    }
}
