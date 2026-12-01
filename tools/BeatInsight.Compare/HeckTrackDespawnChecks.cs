using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;

namespace BeatInsight.Compare;

// Installed track cleanup body; component identity is provided by a controlled host.
static class HeckTrackDespawnChecks
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static GameObject? current;
    static GameObject GameObjectOf(Component controller)=>current??throw new InvalidOperationException("No tracker host");
    static bool ObjectEquality(UnityEngine.Object? a,UnityEngine.Object? b)=>ReferenceEquals(a,b);

    internal static object Run(string gameRoot)
    {
        if(current is not null)throw new InvalidOperationException("Tracker host is not reentrant");
        string hash=Comparison.HashFile(Path.Combine(gameRoot,"Plugins/Heck.dll"));
        if(hash is not ("B34D376D364D0F94ED4B53147C9DEDE1E4A9FE77880EA76B2EB0BA72B2A91DE4" or "9E5163F09E122713543FB69F89799D1121FB712820E6B4350F7A30C5D790793C"))
            throw new InvalidDataException("Reinspect changed tracker hook");
        var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        var trackerType=heck.GetType("Heck.HarmonyPatches.GameObjectTracker",true)!;
        var trackType=heck.GetType("Heck.Animation.Track",true)!;
        var objectType=heck.GetType("Heck.HeckObjectData",true)!;
        var contextCtor=heck.GetType("Heck.Deserialize.DeserializedData",true)!.GetConstructors(Flags).Single();
        var identity=typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!;
        var trackMethods=new Dictionary<string,MethodInfo>();
        foreach(string name in new[]{"AddGameObject","RemoveGameObject"})
            trackMethods[name]=InstalledTranspilerCompiler.Compile(trackType.GetMethod(name,Flags)!,identity,
                (code,operand)=>operand is MethodInfo m&&m.DeclaringType==typeof(UnityEngine.Object)&&m.Name=="op_Equality"
                    ?(OpCodes.Call,typeof(HeckTrackDespawnChecks).GetMethod(nameof(ObjectEquality),BindingFlags.Static|BindingFlags.NonPublic)!):(code,operand)).Method;
        var methods=new Dictionary<string,MethodInfo>();
        foreach(string name in new[]{"AddObject","RemoveObject"})
            methods[name]=InstalledTranspilerCompiler.Compile(trackerType.GetMethod(name,Flags)!,identity,(code,operand)=>
            {
                if(operand is not MethodInfo m)return(code,operand);
                if(m.DeclaringType==typeof(Component)&&m.Name=="get_gameObject")return(OpCodes.Call,typeof(HeckTrackDespawnChecks).GetMethod(nameof(GameObjectOf),BindingFlags.Static|BindingFlags.NonPublic)!);
                return m.DeclaringType==trackType&&trackMethods.TryGetValue(m.Name,out var replacement)?(OpCodes.Call,(object?)replacement):(code,operand);
            },exceptionBlocks:true).Method;
        var noteDespawnCallback=InstalledTranspilerCompiler.Compile(trackerType.GetMethod("<.ctor>b__3_1",Flags)!,identity,
            (code,operand)=>operand is MethodInfo m&&m.DeclaringType==trackerType&&m.Name=="RemoveObject"
                ?(OpCodes.Call,(object?)methods["RemoveObject"]):(code,operand)).Method;
        var notes=OracleBridge.GetItems(GameLoader.Load(gameRoot,"""{"version":"3.3.0","colorNotes":[{"b":1,"c":0,"d":1},{"b":2,"c":1,"d":0}],"bombNotes":[{"b":3,"x":0,"y":0}]}""",120,noodleExtensions:true)).OfType<NoteData>().OrderBy(n=>n.time).ToArray();
        var poolReports=new List<object>();
        int cases=0,failed=0,scenarios=0;var failures=new List<object>();
        void Check(string name,bool pass){cases++;if(!pass){failed++;failures.Add(new{name,scenario=scenarios});}}
        try
        {
            foreach(string controllerName in new[]{"GameNoteController","BombNoteController"})
            foreach(string layout in new[]{"missing","null","empty","single","multiple","duplicate"})
            {
                scenarios++;
                var dictionaries=contextCtor.GetParameters().Select(p=>Activator.CreateInstance(p.ParameterType)!).ToArray();
                var objects=(IDictionary)dictionaries[2];var tracker=RuntimeHelpers.GetUninitializedObject(trackerType);
                trackerType.GetField("_deserializedData",Flags)!.SetValue(tracker,contextCtor.Invoke(dictionaries));
                var controller=RuntimeHelpers.GetUninitializedObject(main.GetType(controllerName,true)!);
                current=(GameObject)RuntimeHelpers.GetUninitializedObject(typeof(GameObject));
                var tracks=Enumerable.Range(0,3).Select(_=>Activator.CreateInstance(trackType,true)!).ToArray();
                int added=0,removed=0;
                foreach(var track in tracks)
                {
                    trackType.GetField("<GameObjects>k__BackingField",Flags)!.SetValue(track,new HashSet<GameObject>(ReferenceEqualityComparer.Instance));
                    trackType.GetEvent("GameObjectAdded",Flags)!.AddEventHandler(track,(Action<GameObject>)(_=>added++));
                    trackType.GetEvent("GameObjectRemoved",Flags)!.AddEventHandler(track,(Action<GameObject>)(_=>removed++));
                }
                HashSet<GameObject> Members(object t)=>(HashSet<GameObject>)trackType.GetProperty("GameObjects",Flags)!.GetValue(t)!;
                object Data(IEnumerable<object>? selected)
                {
                    var data=RuntimeHelpers.GetUninitializedObject(objectType);
                    if(selected!=null)
                    {
                        var list=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(trackType))!;
                        foreach(var t in selected)list.Add(t);
                        objectType.GetField("<Track>k__BackingField",Flags)!.SetValue(data,list);
                    }
                    return data;
                }
                object[] chosen=layout switch{"single"=>new[]{tracks[0]},"multiple"=>tracks,"duplicate"=>new[]{tracks[0],tracks[0]},_=>Array.Empty<object>()};
                if(layout!="missing")objects[notes[0]]=Data(layout=="null"?null:chosen);
                methods["AddObject"].Invoke(null,new[]{tracker,notes[0],controller});
                Check("add-resolves-current-registry",added==chosen.Length&&tracks.Sum(t=>Members(t).Count)==chosen.Distinct(ReferenceEqualityComparer.Instance).Count());
                methods["RemoveObject"].Invoke(null,new[]{tracker,notes[0],controller});
                Check("remove-clears-membership-and-notifies",removed==chosen.Length&&tracks.All(t=>Members(t).Count==0));
                // Reuse the same host object with another source identity/track.
                objects[notes[1]]=Data(new[]{tracks[2]});
                for(int i=0;i<100;i++)
                {
                    methods["AddObject"].Invoke(null,new[]{tracker,notes[1],controller});
                    methods["RemoveObject"].Invoke(null,new[]{tracker,notes[1],controller});
                }
                Check("reuse-does-not-retain-old-membership",tracks.All(t=>Members(t).Count==0)&&added==chosen.Length+100&&removed==chosen.Length+100);
                objects[notes[1]]=Data(new[]{tracks[2]});methods["AddObject"].Invoke(null,new[]{tracker,notes[1],controller});
                objects.Remove(notes[1]);int before=removed;
                methods["RemoveObject"].Invoke(null,new[]{tracker,notes[1],controller});
                Check("missing-binding-is-not-a-global-cleanup",removed==before&&Members(tracks[2]).Contains(current));
                objects[notes[1]]=Data(new[]{tracks[2]});methods["RemoveObject"].Invoke(null,new[]{tracker,notes[1],controller});
                Check("restored-binding-allows-cleanup",tracks.All(t=>Members(t).Count==0));
            }
            foreach(string controllerName in new[]{"GameNoteController","BombNoteController"})foreach(bool changedParent in new[]{false,true})
            {
                scenarios++;
                var dictionaries=contextCtor.GetParameters().Select(p=>Activator.CreateInstance(p.ParameterType)!).ToArray();
                var objects=(IDictionary)dictionaries[2];var tracker=RuntimeHelpers.GetUninitializedObject(trackerType);
                trackerType.GetField("_deserializedData",Flags)!.SetValue(tracker,contextCtor.Invoke(dictionaries));
                var controller=RuntimeHelpers.GetUninitializedObject(main.GetType(controllerName,true)!);
                var source=controllerName=="BombNoteController"?notes[2]:notes[0];
                current=(GameObject)RuntimeHelpers.GetUninitializedObject(typeof(GameObject));
                var track=Activator.CreateInstance(trackType,true)!;
                var members=new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
                trackType.GetField("<GameObjects>k__BackingField",Flags)!.SetValue(track,members);
                var list=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(trackType))!;list.Add(track);
                var data=RuntimeHelpers.GetUninitializedObject(objectType);objectType.GetField("<Track>k__BackingField",Flags)!.SetValue(data,list);objects[source]=data;
                methods["AddObject"].Invoke(null,new[]{tracker,source,controller});
                var poolReport=Newtonsoft.Json.Linq.JObject.FromObject(NativeNotePoolOrderChecks.Run(gameRoot,controller,source,current,changedParent,()=>
                {
                    Check("binding-present-at-manager-notification",objects.Contains(source)&&members.Contains(current));
                    noteDespawnCallback.Invoke(null,new[]{tracker,controller});
                }));
                cases+=(int)poolReport["cases"]!;failed+=(int)poolReport["failed"]!;poolReports.Add(poolReport);
                Check("pool-return-then-notification-clears-track",members.Count==0);
            }
            return new{schemaVersion=1,cases,failed,scenarios,failures,poolReports,gameStarted=false,menuAdmissionChanged=false,
                scope="actual tracker AddObject/RemoveObject/TryGetTrack, DeserializedData.Resolve, Track Add/Remove and copied note-despawn callback reading controller noteData; controlled track fields/component identity; missing/null/empty/multi/duplicate bindings and 100 reuse cycles; poolReports compose copied native managed pool chain and manager notification with cleanup; constructor wiring, native OnDisable/parenting/activation and full component lifecycle excluded"};
        }
        finally{current=null;}
    }
}
