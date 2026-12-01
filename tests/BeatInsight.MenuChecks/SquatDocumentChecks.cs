using System.Reflection;
using BeatInsight.Formats;
using BeatInsight.WallAlert;
using Newtonsoft.Json.Linq;

internal static class SquatDocumentChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var create=(Func<JObject,CancellationToken,string>)typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.SquatDocument")!
            .GetMethod("Create",BindingFlags.NonPublic|BindingFlags.Static)!.CreateDelegate(typeof(Func<JObject,CancellationToken,string>));
        foreach(string json in new[]{
            """{"_version":"2.0.0","_obstacles":[{"_time":1,"_lineIndex":1,"_type":1,"_width":2,"_duration":1}]}""",
            """{"version":"3.3.0","obstacles":[{"b":1,"x":1,"y":2,"w":2,"h":3,"d":1}]}""",
            """{"version":"4.0.0","obstacles":[{"b":1,"i":0}],"obstaclesData":[{"x":1,"y":2,"w":2,"h":3,"d":1}]}""",
            """{"version":"3.3.0","obstacles":[]} """,
            """{"_version":"2.0.0","version":"3.3.0","_obstacles":null,"obstacles":[]} """,
            """{"version":"4.0.0","obstacles":[{"b":1,"i":7}],"obstaclesData":[]} """})
        {
            var root=JObject.Parse(json);root["colorNotes"]=new JArray(new JObject{["unused"]=new string('x',10000)});
            root["customData"]=new JObject{["irrelevant"]="not-wall-data"};string before=root.ToString();
            string compact=create(root,default);var projected=JObject.Parse(compact);
            check(root.ToString()==before&&projected["colorNotes"]==null&&projected["customData"]==null,"Squat projection omits unrelated data without changing source");
            foreach(bool mapping in new[]{false,true})foreach(bool preserve in new[]{false,true})
            {
                int? oldCount=null,newCount=null;Exception? oldError=null,newError=null;
                try{oldCount=WallAlertAdapter.Count(before,120,mapping,false,preserve);}catch(Exception e){oldError=e;}
                try{newCount=WallAlertAdapter.Count(compact,120,mapping,false,preserve);}catch(Exception e){newError=e;}
                check(oldCount==newCount&&oldError?.GetType()==newError?.GetType(),"Compact squat input preserves count/refusal in format and layer mode");
            }
        }
        using var cancel=new CancellationTokenSource();var probe=new CancelValue(cancel.Cancel);
        var frame=new JArray(0,1,2);frame[1]=probe;
        var observed=new JObject{["obstacles"]=new JArray(new JObject{["metadata"]=frame})};
        string unchanged=observed.ToString();probe.Armed=true;bool canceled=false;
        try{create(observed,cancel.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
        probe.Armed=false;
        check(canceled&&probe.Reads>0&&observed.ToString()==unchanged,"Squat streaming projection observes nested cancellation without mutating source");
    }
    sealed class CancelValue : JValue
    {
        readonly Action cancel;internal bool Armed;internal int Reads;
        internal CancelValue(Action cancel):base(.25d){this.cancel=cancel;}
        public override JTokenType Type{get{if(Armed){Reads++;cancel();}return base.Type;}}
    }
}
