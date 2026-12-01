using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using BeatInsight.Mod;
using Newtonsoft.Json.Linq;

internal static class DeserializerSnapshotChecks
{
    static object? Read(object? value,string name)=>value==null?null:
        value.GetType().GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(value)
        ??value.GetType().GetProperty(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(value);
    internal static void Run(Action<bool,string> check)
    {
        var (before,after,references)=Build();var a=JObject.FromObject(before);var b=JObject.FromObject(after);
        check((int)a["moduleCount"]! ==10&&((JArray)a["modules"]!).Count==8&&(bool)a["modulesTruncated"]!,"Deserializer module snapshot is bounded and labels truncation");
        check((bool)a["modules"]![0]!["enabled"]!&&!(bool)a["modules"]![1]!["enabled"]!,"Deserializer snapshot preserves actual enabled states");
        check((int)a["transformed"]!["legacyEnvironment"]! ==200&&a["untransformed"]!["legacyEnvironment"]!.Type==JTokenType.Null,"Transformed/original metadata counts remain distinct");
        check((int)a["transformed"]!["eventsScanned"]! ==128&&(int)a["transformed"]!["eventCount"]! ==130&&(bool)a["transformed"]!["eventsTruncated"]!,"Event prefix reports its bound and truncation");
        check(((JArray)a["transformed"]!["fog"]!).Count==1&&(string?)a["transformed"]!["fog"]![0]!["track"]=="FogMove","Fog search does not scan past the event limit");
        check(!(bool)a["registryReadable"]!&&a["probes"]!["FogMove"]!.Type==JTokenType.Null,"Before snapshot distinguishes unavailable registry from a missing track");
        check((int)b["registryCount"]! ==1&&(bool)b["probes"]!["FogMove"]!&&!(bool)b["probes"]!["BottomBackground"]!,"After snapshot captures registry count and selected names");
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        check(references.All(w=>!w.IsAlive),"Retained diagnostic DTO does not retain manager, maps, events or registry");
        GC.KeepAlive(before);GC.KeepAlive(after);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static (object Before,object After,WeakReference[] References) Build()
    {
        var manager=new FakeManager();var map=new FakeMap();var original=new FakeMap();
        original.customData.Clear();var registry=new Hashtable{{"FogMove",new object()}};
        var before=DeserializerDiagnosticSnapshot.Capture(manager,new FakeLevel(),map,original,null,Read);
        var after=DeserializerDiagnosticSnapshot.Capture(manager,new FakeLevel(),map,original,registry,Read);
        if(manager._customDataDeserializers.Length!=10||map.customEventDatas.Length!=130||registry.Count!=1)throw new Exception("Snapshot mutated its inputs");
        return(before,after,new[]{new WeakReference(manager),new WeakReference(map),new WeakReference(original),new WeakReference(registry),new WeakReference(map.customEventDatas)});
    }
    sealed class FakeLevel{public string levelID="test";}
    sealed class FakeManager{public FakeRegistration[] _customDataDeserializers=Enumerable.Range(0,10).Select(i=>new FakeRegistration{Id="module-"+i,Enabled=i%2==0}).ToArray();}
    sealed class FakeRegistration{public string Id="";public bool Enabled;public ConstructorInfo? _constructor=typeof(object).GetConstructor(Type.EmptyTypes);public object? _instance=null;}
    sealed class FakeMap
    {
        public Version version=new(2,0,0);
        public Hashtable customData=new(){{"_environment",new object[200]}};
        public FakeEvent[] customEventDatas=Enumerable.Range(0,130).Select(i=>new FakeEvent{eventType=i is 0 or 129?"AssignFogTrack":"AnimateTrack"}).ToArray();
    }
    sealed class FakeEvent{public string eventType="";public Hashtable customData=new(){{"_track","FogMove"}};}
}
