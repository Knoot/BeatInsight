using System.Reflection;
using BeatInsight.Formats;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class FakeWallDocumentChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var create=(Func<JObject,int,CancellationToken,string>)typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleFakeData")!
            .GetMethod("WithoutFakeWallsCancelable",BindingFlags.Static|BindingFlags.NonPublic)!.CreateDelegate(typeof(Func<JObject,int,CancellationToken,string>));
        foreach(int major in new[]{2,3})foreach(string kind in new[]{"missing","empty","real","fake","mixed","invalid","null","metadata"})
        {
            string name=major==2?"_obstacles":"obstacles",version=major==2?"_version":"version",data=major==2?"_customData":"customData",flag=major==2?"_fake":"NE_fake";
            var root=new JObject{[version]=major+".0.0"};
            if(kind!="missing")root[name]=new JArray();
            if(kind is not ("missing" or "empty"))
            {
                ((JArray)root[name]!).Add(new JObject{["b"]=1,[data]=new JObject{[flag]=kind=="invalid"?new JValue(1):kind=="null"?JValue.CreateNull():new JValue(kind is "fake" or "mixed")}});
                if(kind=="mixed")((JArray)root[name]!).Add(new JObject{["b"]=2,["metadata"]=new JArray(1,"text",true,JValue.CreateNull())});
                if(kind=="metadata")root[name]![0]![data]!["animation"]=JObject.Parse("""{"offsetPosition":[[0,0,0,0],[1,2,3,1]],"text":"quoted \" value"}""");
            }
            string before=root.ToString();string? expected=null,actual=null;Exception? oldError=null,newError=null;
            try
            {
                var output=new JObject{[version]=root[version]?.DeepClone()??new JValue(major+".0.0")};var selected=new JArray();output[name]=selected;
                if(root[name] is JArray walls)foreach(var wall in walls)
                {
                    var value=wall[data]?[flag];
                    if(value!=null&&value.Type!=JTokenType.Null&&value.Type!=JTokenType.Boolean)throw new NotSupportedException();
                    if((bool?)value!=true)selected.Add(wall.DeepClone());
                }
                expected=output.ToString(Formatting.None);
            }
            catch(Exception e){oldError=e;}
            try{actual=create(root,major,default);}catch(Exception e){newError=e;}
            check(expected==actual&&oldError?.GetType()==newError?.GetType(),"Streaming fake-wall document matches prior clone output/refusal: "+major+"/"+kind);
            check(root.ToString()==before,"Streaming fake-wall document preserves source: "+major+"/"+kind);
        }
        foreach(int major in new[]{2,3})
        {
            using var cancel=new CancellationTokenSource();var probe=new CancelValue(cancel.Cancel);
            var nested=new JArray(0,1,2);nested[1]=probe;
            var root=new JObject{[major==2?"_obstacles":"obstacles"]=new JArray(new JObject{["metadata"]=nested})};
            string before=root.ToString();probe.Armed=true;bool canceled=false;
            try{create(root,major,cancel.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            probe.Armed=false;
            check(canceled&&probe.Reads>0&&root.ToString()==before,"Fake-wall document cancels within nested wall without source mutation: "+major);
        }
    }
    sealed class CancelValue : JValue
    {
        readonly Action cancel;internal bool Armed;internal int Reads;
        internal CancelValue(Action cancel):base(.25d){this.cancel=cancel;}
        public override JTokenType Type{get{if(Armed){Reads++;cancel();}return base.Type;}}
    }
}
