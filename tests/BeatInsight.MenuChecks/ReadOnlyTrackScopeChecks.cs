using System.Reflection;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

internal static class ReadOnlyTrackScopeChecks
{
    delegate bool Select(JObject root,JArray events,bool notes,bool walls,out IReadOnlyList<JToken> selected,CancellationToken token);
    internal static void Run(Action<bool,string> check)
    {
        var select=(Select)typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleTrackScope")!
            .GetMethod("TrySelectReadOnly",BindingFlags.Static|BindingFlags.NonPublic)!.CreateDelegate(typeof(Select));
        JObject Source()=>JObject.Parse("""{"colorNotes":[{"b":1,"c":0,"customData":{"track":["notes","extra"]}}],"obstacles":[{"b":2,"customData":{"track":"walls"}}],"customData":{"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"notes","dissolve":[1]}},{"b":1,"t":"AnimateTrack","d":{"track":"walls","offsetPosition":[0,0,0]}},{"b":2,"t":"AnimateTrack","d":{"track":["notes","walls"],"scale":[1,1,1]}}]}}""");
        foreach(bool notes in new[]{false,true})foreach(bool walls in new[]{false,true})
        {
            var root=Source();var events=(JArray)root["customData"]!["customEvents"]!;string before=root.ToString();
            var expected=events.Where((_,i)=>i==0?notes:i==1?walls:notes||walls).ToArray();
            bool accepted=select(root,events,notes,walls,out var selected,default);
            check(accepted&&selected.SequenceEqual(expected,ReferenceEqualityComparer.Instance),"Read-only scope preserves selected order/identity for note/wall masks");
            check(root.ToString()==before&&events.All(e=>ReferenceEquals(e.Parent,events)),"Read-only scope preserves source parent ownership");
        }
        foreach(string invalid in new[]{"""{"b":0,"t":"AssignPlayerToTrack","d":{"track":"other"}}""","""{"b":0,"t":"AnimateTrack","d":{"track":"other","scale":[1,1]}}""","""{"b":0,"t":"AnimateTrack","d":{"track":"other","unknown":1}}"""})
        {
            var root=Source();var events=(JArray)root["customData"]!["customEvents"]!;events.Add(JObject.Parse(invalid));
            string before=root.ToString();check(!select(root,events,true,false,out _,default)&&root.ToString()==before,"Unrelated invalid events still reject scope without mutation");
        }
        var blocked=Source();blocked["customData"]!["environment"]=new JArray(new JObject{["track"]="other"});
        check(!select(blocked,(JArray)blocked["customData"]!["customEvents"]!,true,false,out _,default),"Environment guard remains closed");
        foreach(int index in new[]{0,1})
        {
            using var cancel=new CancellationTokenSource();var probe=new CancelValue(cancel.Cancel);
            var root=Source();var events=(JArray)root["customData"]!["customEvents"]!;
            var frames=JArray.Parse("[[0,0,0,0],[0,0,0,1]]");frames[index]![0]=probe;
            events[0]!["d"]!["offsetPosition"]=frames;string before=root.ToString();probe.Armed=true;bool canceled=false;
            try{select(root,events,true,false,out _,cancel.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            probe.Armed=false;
            check(canceled&&probe.Reads>0&&root.ToString()==before,"Read-only scope propagates first/last nested curve cancellation");
        }
    }
    sealed class CancelValue : JValue
    {
        readonly Action cancel;internal bool Armed;internal int Reads;
        internal CancelValue(Action cancel):base(.25d){this.cancel=cancel;}
        public override JTokenType Type{get{if(Armed){Reads++;cancel();}return base.Type;}}
    }
}
