using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BeatInsight.Formats;
using Mono.Cecil;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

// Clock-only metadata copies: no geometry, hierarchy or physical-lifetime admission.
static class NoodleV2PlayerClockChecks
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static string[] Names(object? value)=>value is string s?new[]{s}:value is IEnumerable a?a.Cast<object>().OfType<string>().ToArray():Array.Empty<string>();
    sealed record Envelope(float Beat,float Time,float Spawn,float JumpEnd,bool Colored,string[] Tracks);
    static string Snapshot(BeatmapData map)=>Comparison.Hash(new JArray(OracleBridge.GetItems(map).OfType<NoteData>().Select(note=>
        new JObject(note.GetType().GetProperties(BindingFlags.Instance|BindingFlags.Public)
            .Where(p=>p.GetIndexParameters().Length==0&&(p.PropertyType.IsPrimitive||p.PropertyType.IsEnum||p.Name=="customData"))
            .OrderBy(p=>p.Name,StringComparer.Ordinal).Select(p=>new JProperty(p.Name,p.GetValue(note) is {} v?JToken.FromObject(v):JValue.CreateNull()))))).ToString());

    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,string inventory)
    {
        var inputs=new List<(string Name,JObject Root,float Bpm,float Speed,float Offset,bool Real)>();var sources=new List<object>();
        foreach(string version in new[]{"2.2.0","2.6.0"})foreach(float bpm in new[]{90f,180f})
        foreach(bool named in new[]{false,true})foreach(bool multiple in new[]{false,true})
        {
            var root=JObject.Parse("""{"_version":"2.6.0","_notes":[],"_obstacles":[],"_events":[],"_customData":{"_customEvents":[{"_time":4,"_type":"AssignPlayerToTrack","_data":{"_track":"second"}},{"_time":2,"_type":"AssignPlayerToTrack","_data":{"_track":"first"}},{"_time":4,"_type":"AnimateTrack","_data":{"_track":"second","_duration":0,"_position":[0,0,80]}},{"_time":4,"_type":"AnimateTrack","_data":{"_track":"second","_duration":0,"_position":[0,0,200]}}]}}""");
            root["_version"]=version;
            var controls=(JArray)root["_customData"]!["_customEvents"]!;
            // The final assignment at the same instant supersedes the earlier one.
            controls.Add(JObject.Parse("""{"_time":4,"_type":"AssignPlayerToTrack","_data":{"_track":"first"}}"""));
            var definitions=new JArray();
            foreach(int index in new[]{2,3})
            {
                if(multiple)controls[index]!["_data"]!["_track"]=new JArray("second","first");
                if(named)
                {
                    definitions.Add(new JObject{["_name"]="curve"+index,["_points"]=controls[index]!["_data"]!["_position"]!.DeepClone()});
                    controls[index]!["_data"]!["_position"]="curve"+index;
                }
            }
            root["_customData"]!["_pointDefinitions"]=definitions;
            if(named)((JObject)controls[3]!["_data"]!).Remove("_duration");
            foreach(string variant in new[]{"none","speed","offset","both","fake","bomb"})
            {
                var metadata=new JObject{["_track"]=variant=="none"?"first":"second"};
                if(variant is "speed" or "both")metadata["_noteJumpMovementSpeed"]=24;
                if(variant is "offset" or "both")metadata["_noteJumpStartBeatOffset"]=.75f;
                if(variant=="fake")metadata["_fake"]=true;
                ((JArray)root["_notes"]!).Add(new JObject{["_time"]=3.875f,["_lineIndex"]=0,["_lineLayer"]=0,["_type"]=variant=="bomb"?3:0,["_cutDirection"]=1,["_customData"]=metadata});
            }
            inputs.Add(($"control-{version}-{bpm}-{named}-{multiple}",root,bpm,16,-.25f,false));
        }
        foreach(var request in JArray.Parse(File.ReadAllText(inventory)).Select(j=>j.ToObject<MapCase>()!))
        {
            var info=LocalMap.Info(request.Folder);var path=LocalMap.SafePath(request.Folder,request.File);
            var root=JObject.Parse(File.ReadAllText(path));
            var selected=info["_difficultyBeatmapSets"]!.Single(s=>(string?)s["_beatmapCharacteristicName"]==request.Characteristic)["_difficultyBeatmaps"]!
                .Single(d=>(string?)d["_beatmapFilename"]==request.File&&(string?)d["_difficulty"]==request.Difficulty);
            string name=$"real-{inputs.Count}-{request.Difficulty}";
            inputs.Add((name,root,(float)info["_beatsPerMinute"]!,(float)selected["_noteJumpMovementSpeed"]!,(float)selected["_noteJumpStartBeatOffset"]!,true));
            sources.Add(new{name,request.Characteristic,request.Difficulty,request.File,mapSha256=Comparison.HashFile(path),infoSha256=Comparison.Hash(info.ToString())});
        }
        var results=new List<object>();int cases=0,failed=0;
        foreach(var input in inputs)
        {
            if(!Version.TryParse((string?)input.Root["_version"],out var version)||version.Major!=2)throw new InvalidDataException("v2 player clock input required");
            if(input.Root["_events"]!.Any(e=>(int?)e["_type"]==100)||input.Root["_BPMChanges"] is JArray {Count:>0}||input.Root["_customData"]?["_BPMChanges"] is JArray {Count:>0})
                throw new InvalidDataException("v2 player clocks require constant BPM");
            string before=input.Root.ToString();var map=load(input.Root,input.Bpm);string objectsBefore=Snapshot(map);
            var raw=((JArray)input.Root["_customData"]!["_customEvents"]!).Select((e,index)=>new{Event=e,Index=index}).OrderBy(e=>(float)e.Event["_time"]!).ToArray();
            var native=((IEnumerable)map.GetType().GetProperty("customEventDatas")!.GetValue(map)!).Cast<object>().ToArray();
            if(native.Length!=raw.Length)throw new InvalidDataException("Custom event count changed");
            var assignments=new List<(int Index,float Beat,float Time,string Track)>();var orderedPlayerEvents=new List<object>();
            int orderChecks=0,orderFailed=0;
            for(int i=0;i<native.Length;i++)
            {
                var e=native[i];string kind=(string)e.GetType().GetProperty("eventType")!.GetValue(e)!;
                float time=(float)e.GetType().GetProperty("time")!.GetValue(e)!;
                var metadata=(IDictionary)e.GetType().GetProperty("customData")!.GetValue(e)!;
                bool pass=kind==(string?)raw[i].Event["_type"]&&Math.Abs(time-(float)raw[i].Event["_time"]!*60/input.Bpm)<.0002f
                    &&JToken.DeepEquals(JToken.FromObject(metadata),raw[i].Event["_data"]);
                orderChecks++;if(!pass)orderFailed++;
                if(kind=="AssignPlayerToTrack")assignments.Add((raw[i].Index,(float)raw[i].Event["_time"]!,time,(string)metadata["_track"]!));
            }
            if(assignments.Count==0)throw new InvalidDataException("No player assignments");
            var actors=assignments.Select(a=>a.Track).ToHashSet(StringComparer.Ordinal);
            foreach(var e in raw.Where(e=>(string?)e.Event["_type"]=="AnimateTrack"&&Names(JTokenToNames(e.Event["_data"]?["_track"])).Any(actors.Contains)))
                orderedPlayerEvents.Add(new{sourceIndex=e.Index,beat=(float)e.Event["_time"]!,data=e.Event["_data"]!.DeepClone()});
            var policies=new List<object>();var failures=new List<object>();int clockChecks=0,resets=0,clockFailures=0,windowChecks=0,windowFailed=0;
            foreach(var policy in new[]{(Mode:0,Offset:0f,Half:.5f),(Mode:0,Offset:-1f,Half:.5f),(Mode:0,Offset:1f,Half:.5f),
                (Mode:1,Offset:0f,Half:.25f),(Mode:1,Offset:0f,Half:.5f),(Mode:1,Offset:0f,Half:1.5f)})
            {
                var probe=new Probe(gameRoot,input.Bpm,input.Speed,input.Offset,policy.Mode,policy.Offset,policy.Half);
                var envelopes=new List<Envelope>();int notes=0,bombs=0,fakes=0,overrides=0;
                foreach(var note in OracleBridge.GetItems(map).OfType<NoteData>())
                {
                    if(CustomObjectFlags.IsFake(note)){fakes++;continue;}
                    bool colored=(int)note.colorType is 0 or 1;
                    if(!colored&&note.gameplayType.ToString()!="Bomb")throw new InvalidDataException("Unexpected clock object");
                    var metadata=(IDictionary)note.GetType().GetProperty("customData")!.GetValue(note)!;
                    var value=probe.Read(note,metadata);clockChecks++;resets++;
                    if(!value.ClockPass)clockFailures++;if(!value.ResetPass)clockFailures++;
                    if((!value.ClockPass||!value.ResetPass)&&failures.Count<16)failures.Add(new{policy.Mode,policy.Offset,policy.Half,note.beat,value.Expected,value.Native,actualHalf=value.Half,value.ActualSpeed,value.EffectiveSpeed,value.ClockPass,value.ResetPass});
                    if(value.Override)overrides++;
                    envelopes.Add(new(note.beat,note.time,note.time-value.Ahead,note.time+value.Half,colored,Names(metadata["_track"])));
                    if(colored)notes++;else bombs++;
                }
                var windows=new List<object>();
                for(int i=0;i<assignments.Count;i++)
                {
                    var a=assignments[i];float end=i+1<assignments.Count?assignments[i+1].Time:float.PositiveInfinity;
                    var overlaps=envelopes.Where(n=>a.Time<end&&n.Spawn<end&&n.JumpEnd>a.Time).ToArray();
                    if(!input.Real)
                    {
                        windowChecks++;
                        bool expected=i==1?overlaps.Length==0:overlaps.Length==5&&overlaps.Count(n=>n.Colored&&n.Tracks.Contains(a.Track,StringComparer.Ordinal))==1
                            &&overlaps.Count(n=>!n.Colored)==1&&overlaps.Count(n=>n.Time<a.Time)==(i==2?5:0);
                        if(!expected)windowFailed++;
                    }
                    windows.Add(new{sourceIndex=a.Index,beat=a.Beat,time=a.Time,track=a.Track,endTime=float.IsFinite(end)?(float?)end:null,
                        directNotes=overlaps.Count(n=>n.Colored&&n.Tracks.Contains(a.Track,StringComparer.Ordinal)),
                        otherNotes=overlaps.Count(n=>n.Colored&&!n.Tracks.Contains(a.Track,StringComparer.Ordinal)),
                        directBombs=overlaps.Count(n=>!n.Colored&&n.Tracks.Contains(a.Track,StringComparer.Ordinal)),
                        otherBombs=overlaps.Count(n=>!n.Colored&&!n.Tracks.Contains(a.Track,StringComparer.Ordinal)),
                        notesBeforeAssignment=overlaps.Count(n=>n.Colored&&n.Time<a.Time),
                        boundarySamples=overlaps.Where(n=>n.Time<a.Time).Take(16).Select(n=>new{n.Beat,n.Time,n.Spawn,n.JumpEnd,n.Colored,n.Tracks}).ToArray()});
                }
                int expectedNotes=((JArray)input.Root["_notes"]!).Count(n=>(int?)n["_type"] is 0 or 1&&(bool?)n["_customData"]?["_fake"]!=true);
                int expectedBombs=((JArray)input.Root["_notes"]!).Count(n=>(int?)n["_type"]==3&&(bool?)n["_customData"]?["_fake"]!=true);
                if(notes!=expectedNotes||bombs!=expectedBombs)throw new InvalidDataException("Real clock object count changed");
                policies.Add(new{mode=policy.Mode,policy.Offset,policy.Half,notes,bombs,fakes,overrides,windows});
            }
            var fastDispatch=JObject.FromObject(NoodleV2PlayerDispatchChecks.Run(gameRoot,load,input.Root,input.Bpm));
            bool unchanged=before==input.Root.ToString()&&objectsBefore==Snapshot(map);
            int errors=orderFailed+clockFailures+windowFailed+(unchanged?0:1)+(int)fastDispatch["failed"]!;cases+=orderChecks+clockChecks+resets+windowChecks+1+(int)fastDispatch["cases"]!;failed+=errors;
            results.Add(new{input.Name,input.Real,orderChecks,orderFailed,clockChecks,resets,clockFailures,windowChecks,windowFailed,failures,unchanged,assignments=assignments.Select(a=>new{sourceIndex=a.Index,beat=a.Beat,time=a.Time,track=a.Track}),orderedPlayerEvents,policies,fastDispatch});
        }
        return new{schemaVersion=1,cases,failed,realCases=inputs.Count(i=>i.Real),sources,results,gameStarted=false,menuAdmissionChanged=false,
            scope="actual custom v2 loader event times and stable equal-time source metadata order; six isolated jump policies, native selector/provider/clock-only NoodleNoteData metadata copies and InitObject/reset versus independent/Core half-jump math; direct track windows only, not active parent bindings; conservative spawn-to-nominal-jump-end envelopes, no collision/despawn, scheduling, pose, song-speed modifiers or support admission"};
    }

    static object? JTokenToNames(JToken? value)=>value is JArray a?a.Select(n=>(string)n!).ToArray():(object?)(string?)value;

    sealed class Probe
    {
        readonly object wrapper,original,context;readonly IDictionary objects;readonly ConstructorInfo noteCtor;readonly Type metadataType;
        readonly MethodInfo initObject,calculate;readonly float bpm,speed,selected,baseline;readonly int mode;readonly bool updated;
        internal Probe(string gameRoot,float bpm,float speed,float offset,int mode,float playerOffset,float fixedHalf)
        {
            this.bpm=bpm;this.speed=speed;this.mode=mode;
            if(!float.IsFinite(bpm)||bpm<=0||!float.IsFinite(speed)||speed<=0||!float.IsFinite(offset))throw new InvalidDataException("Invalid clock settings");
            foreach(var pin in new[]{("Main","A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E"),("Core","BBCBE0D57CDCD3B5DD8E84AC9A59744A4B6C828ECD9BCE72D973C83B18D17097")})
                if(Comparison.HashFile(Path.Combine(gameRoot,"Beat Saber_Data/Managed",pin.Item1+".dll"))!=pin.Item2)throw new InvalidDataException("Reinspect changed clock provider");
            var main=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"));
            var core=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Core.dll"));
            var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
            var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
            metadataType=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="CustomJSONData").GetType("CustomJSONData.CustomBeatmap.CustomData",true)!;
            updated=Comparison.HashFile(noodle.Location)=="27AEA38F44F70D3E0EC4A1893E958BCC2FE3F5E4C6247FE780B331CB4C1F8B89";
            var selector=main.GetType("BeatmapObjectSpawnControllerHelpers",true)!.GetMethod("GetNoteJumpValues")!;
            var settingsType=selector.GetParameters()[0].ParameterType;var settings=RuntimeHelpers.GetUninitializedObject(settingsType);
            settingsType.GetField("_noteJumpDurationTypeSettings",Flags)!.SetValue(settings,Enum.ToObject(settingsType.GetProperty("noteJumpDurationTypeSettings",Flags)!.PropertyType,mode));
            settingsType.GetField("_noteJumpStartBeatOffset",Flags)!.SetValue(settings,playerOffset);settingsType.GetField("_noteJumpFixedDuration",Flags)!.SetValue(settings,fixedHalf);
            object?[] args={settings,offset,null,null};selector.Invoke(null,args);selected=(float)args[3]!;
            if(Convert.ToInt32(args[2])!=(mode==0?1:2)||Math.Abs(selected-(mode==0?offset+playerOffset:fixedHalf))>1e-6)throw new InvalidDataException("Jump selector changed");
            var provider=main.GetType("VariableMovementDataProvider",true)!;original=RuntimeHelpers.GetUninitializedObject(provider);
            var head=provider.GetField("_playerTransforms",Flags)!;head.SetValue(original,RuntimeHelpers.GetUninitializedObject(head.FieldType));
            var init=provider.GetMethod("Init",Flags)!;
            init.Invoke(original,init.GetParameters().Select(p=>p.Name switch{
                "startHalfJumpDurationInBeats"=>(object)4f,"maxHalfJumpDistance"=>18f,"noteJumpMovementSpeed"=>speed,"bpm"=>bpm,"minRelativeNoteJumpSpeed"=>0f,
                "noteJumpValueType"=>args[2]!,"noteJumpValue"=>selected,"centerPosition"=>new Vector3(0,0,0),"forwardVector"=>new Vector3(0,0,1),
                _=>throw new InvalidDataException("Movement Init changed")}).ToArray());
            var movementType=main.GetType("BeatmapObjectSpawnMovementData",true)!;var movement=RuntimeHelpers.GetUninitializedObject(movementType);
            movementType.GetField("_startHalfJumpDurationInBeats",Flags)!.SetValue(movement,4f);movementType.GetField("_maxHalfJumpDistance",Flags)!.SetValue(movement,18f);
            var ctor=heck.GetType("Heck.Deserialize.DeserializedData",true)!.GetConstructors(Flags).Single();var dictionaries=ctor.GetParameters().Select(p=>Activator.CreateInstance(p.ParameterType)!).ToArray();
            context=ctor.Invoke(dictionaries);objects=(IDictionary)dictionaries[2];
            var type=noodle.GetType("NoodleExtensions.Managers.NoodleMovementDataProvider",true)!;wrapper=RuntimeHelpers.GetUninitializedObject(type);
            foreach(var pair in new (string Field,object Value)[]{("_original",original),("_deserializedData",context),("_movementData",movement),("_oneBeatDuration",60/bpm),("_noteJumpStartBeatOffset",selected),("_noteJumpValueType",args[2]!)})type.GetField(pair.Field,Flags)!.SetValue(wrapper,pair.Value);
            initObject=type.GetMethod("InitObject",Flags)!;noteCtor=noodle.GetType("NoodleExtensions.NoodleNoteData",true)!.GetConstructors(Flags).Single();
            if(!noteCtor.GetParameters().Select(p=>p.Name).SequenceEqual(new[]{"noteData","customData","bpm","pointDefinitions","beatmapTracks","v2","leftHanded"}))throw new InvalidDataException("Reinspect note metadata constructor signature");
            using(var module=ModuleDefinition.ReadModule(noodle.Location))
            {
                var body=module.Types.Single(t=>t.Name=="NoodleMovementDataProvider").Methods.Single(m=>m.Name=="InitObject").Body;
                string baseName=noodle.GetType("NoodleExtensions.NoodleObjectData",true)!.FullName!;
                var readers=body.Instructions.Select(i=>i.Operand).OfType<MethodReference>().Where(m=>m.DeclaringType.FullName==baseName).Select(m=>m.Name).Distinct().Order(StringComparer.Ordinal).ToArray();
                if(!readers.SequenceEqual(new[]{"get_Njs","get_SpawnOffset"})||body.Instructions.Any(i=>i.Operand is FieldReference f&&f.DeclaringType.FullName==baseName))throw new InvalidDataException("Clock metadata projection requires timing-only readers");
            }
            calculate=core.GetType("CoreMathUtils",true)!.GetMethod("CalculateHalfJumpDurationInBeats")!;baseline=Read("halfJumpDuration");
        }
        float Read(string name)=>(float)wrapper.GetType().GetProperty(name,Flags)!.GetValue(wrapper)!;
        internal (float Half,float Ahead,bool Override,bool ClockPass,bool ResetPass,float Expected,float Native,float EffectiveSpeed,float ActualSpeed) Read(NoteData note,IDictionary source)
        {
            var metadata=(IDictionary)Activator.CreateInstance(metadataType)!;
            foreach(string key in new[]{"_noteJumpMovementSpeed","_noteJumpStartBeatOffset"})if(source[key]!=null)metadata[key]=source[key];
            var p=noteCtor.GetParameters();objects[note]=noteCtor.Invoke(new object[]{note,metadata,bpm,Activator.CreateInstance(p[3].ParameterType)!,Activator.CreateInstance(p[4].ParameterType)!,true,false});
            initObject.Invoke(wrapper,new object[]{note});
            float njs=source["_noteJumpMovementSpeed"]==null?speed:Convert.ToSingle(source["_noteJumpMovementSpeed"]);
            float value=source["_noteJumpStartBeatOffset"]==null?selected:Convert.ToSingle(source["_noteJumpStartBeatOffset"]);
            if(!float.IsFinite(njs)||njs<=0||!float.IsFinite(value))throw new InvalidDataException("Invalid per-note jump settings");
            bool overridden=metadata.Count>0,beats=mode==0||overridden&&updated;
            float halfBeats=4;while(njs*(60/bpm)*halfBeats>18-.001f)halfBeats*=.5f;halfBeats=Math.Max(.25f,halfBeats+value);
            float expected=beats?halfBeats*60/bpm:value,native=beats?(float)calculate.Invoke(null,new object[]{4f,18f,njs,60/bpm,value})!*60/bpm:value;
            float half=Read("halfJumpDuration"),ahead=Read("spawnAheadTime"),move=Read("moveDuration");
            float actualSpeed=Read("noteJumpSpeed");
            bool pass=Math.Abs(half-expected)<1e-5&&Math.Abs(half-native)<1e-5&&Math.Abs(ahead-half-move)<1e-5&&actualSpeed==njs;
            objects.Remove(note);initObject.Invoke(wrapper,new object[]{note});
            bool reset=Math.Abs(Read("halfJumpDuration")-baseline)<1e-5&&Read("noteJumpSpeed")==speed;
            return(half,ahead,overridden,pass,reset,expected,native,njs,actualSpeed);
        }
    }
}
