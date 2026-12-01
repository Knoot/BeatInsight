using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

// Controlled spawn/jump clocks for isolated jump policies, never actual Unity object lifetime.
static class NoodlePlayerClockChecks
{
    internal static object Run(string gameRoot,JObject root,JObject info,BeatmapData map,MapCase selection,float bpm)
    {
        var normal=JObject.FromObject(Evaluate(gameRoot,root,info,map,selection,bpm,0,0,.5f));
        normal["normalFailed"]=(int)normal["failed"]!;
        var policies=new JArray();
        foreach(var policy in new[]{(Mode:0,Offset:-1f,Half:.5f),(Mode:0,Offset:1f,Half:.5f),
            (Mode:1,Offset:0f,Half:.25f),(Mode:1,Offset:0f,Half:.5f),(Mode:1,Offset:0f,Half:1.5f)})
        {
            var report=JObject.FromObject(Evaluate(gameRoot,root,info,map,selection,bpm,policy.Mode,policy.Offset,policy.Half));
            normal["failed"]=(int)normal["failed"]!+(int)report["failed"]!;policies.Add(report);
        }
        normal["otherPolicies"]=policies;normal["policyCount"]=policies.Count+1;
        normal["arcProviderAudit"]=JObject.FromObject(NoodleArcProviderChecks.Audit(gameRoot));return normal;
    }

    static object Evaluate(string gameRoot,JObject root,JObject info,BeatmapData map,MapCase selection,float bpm,int policyMode,float playerOffset,float fixedHalf)
    {
        foreach(var pin in new[]{("Main","A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E"),
            ("Core","BBCBE0D57CDCD3B5DD8E84AC9A59744A4B6C828ECD9BCE72D973C83B18D17097")})
            if(Comparison.HashFile(Path.Combine(gameRoot,"Beat Saber_Data/Managed",pin.Item1+".dll"))!=pin.Item2)
                throw new InvalidDataException("Reinspect changed native clock provider: "+pin.Item1);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var selected=info["difficultyBeatmaps"] is JArray modern?modern.Single(d=>(string?)d["beatmapDataFilename"]==selection.File&&(string?)d["characteristic"]==selection.Characteristic&&(string?)d["difficulty"]==selection.Difficulty)
            :info["_difficultyBeatmapSets"]!.Single(s=>(string?)s["_beatmapCharacteristicName"]==selection.Characteristic)["_difficultyBeatmaps"]!.Single(d=>(string?)d["_beatmapFilename"]==selection.File&&(string?)d["_difficulty"]==selection.Difficulty);
        float speed=(float)(selected["noteJumpMovementSpeed"]??selected["_noteJumpMovementSpeed"])!;
        float offset=(float)(selected["noteJumpStartBeatOffset"]??selected["_noteJumpStartBeatOffset"])!;
        if(!float.IsFinite(bpm)||bpm<=0||!float.IsFinite(speed)||speed<=0||!float.IsFinite(offset))throw new InvalidDataException("Invalid normal clock inputs");
        if(root["bpmEvents"] is JArray {Count:>0}||root["njsEvents"] is JArray {Count:>0})throw new InvalidDataException("Clock probe requires constant BPM/NJS");
        var events=(JArray)root["customData"]!["customEvents"]!;
        var assignment=events.Single(e=>(string?)e["t"]=="AssignPlayerToTrack");string actor=(string)assignment["d"]!["track"]!;
        var parent=events.Single(e=>(string?)e["t"]=="AssignTrackParent"&&(string?)e["d"]?["parentTrack"]==actor);
        var children=((JArray)parent["d"]!["childrenTracks"]!).Select(n=>(string)n!).ToHashSet(StringComparer.Ordinal);
        var animation=events.Single(e=>(string?)e["t"]=="AnimateTrack"&&e["d"]?["track"]?.Type==JTokenType.String&&(string?)e["d"]!["track"]==actor);
        float startBeat=(float)animation["b"]!,endBeat=startBeat+(float)animation["d"]!["duration"]!;
        if(!float.IsFinite(startBeat)||!float.IsFinite(endBeat)||endBeat<=startBeat)throw new InvalidDataException("Invalid player event interval");
        var preparedEvents=((IEnumerable)map.GetType().GetProperty("customEventDatas")!.GetValue(map)!).Cast<object>();
        var nativeEvent=preparedEvents.Single(e=>(string?)e.GetType().GetProperty("eventType")!.GetValue(e)=="AnimateTrack"
            &&((IDictionary)e.GetType().GetProperty("customData")!.GetValue(e)!)["track"] is string target&&target==actor);
        float start=(float)nativeEvent.GetType().GetProperty("time")!.GetValue(nativeEvent)!;
        if(Math.Abs(start-startBeat*60/bpm)>.0001f)throw new InvalidDataException("Native player event clock disagrees with constant BPM");
        float end=start+(endBeat-startBeat)*60/bpm;
        var main=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"));
        var core=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Core.dll"));
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
        var helper=main.GetType("BeatmapObjectSpawnControllerHelpers",true)!.GetMethod("GetNoteJumpValues")!;
        var settingsType=helper.GetParameters()[0].ParameterType;var settings=RuntimeHelpers.GetUninitializedObject(settingsType);
        var mode=settingsType.GetProperty("noteJumpDurationTypeSettings",flags)!;
        settingsType.GetField("_noteJumpDurationTypeSettings",flags)!.SetValue(settings,Enum.ToObject(mode.PropertyType,policyMode));
        settingsType.GetField("_noteJumpStartBeatOffset",flags)!.SetValue(settings,playerOffset);settingsType.GetField("_noteJumpFixedDuration",flags)!.SetValue(settings,fixedHalf);
        object?[] jumpArgs={settings,offset,null,null};helper.Invoke(null,jumpArgs);
        float selectedValue=(float)jumpArgs[3]!;
        if(Convert.ToInt32(jumpArgs[2])!=(policyMode==0?1:2)||Math.Abs(selectedValue-(policyMode==0?offset+playerOffset:fixedHalf))>1e-6)
            throw new InvalidDataException("Real-map jump policy selection changed");
        bool updated=Comparison.HashFile(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"))=="27AEA38F44F70D3E0EC4A1893E958BCC2FE3F5E4C6247FE780B331CB4C1F8B89";
        var providerType=main.GetType("VariableMovementDataProvider",true)!;var provider=RuntimeHelpers.GetUninitializedObject(providerType);
        var playerField=providerType.GetField("_playerTransforms",flags)!;playerField.SetValue(provider,RuntimeHelpers.GetUninitializedObject(playerField.FieldType));
        var init=providerType.GetMethod("Init",flags)!;
        var initArgs=init.GetParameters().Select(p=>p.Name switch{
            "startHalfJumpDurationInBeats"=>(object)4f,"maxHalfJumpDistance"=>18f,"noteJumpMovementSpeed"=>speed,"bpm"=>bpm,"minRelativeNoteJumpSpeed"=>0f,
            "noteJumpValueType"=>jumpArgs[2]!,"noteJumpValue"=>jumpArgs[3]!,"centerPosition"=>new Vector3(0,0,0),"forwardVector"=>new Vector3(0,0,1),
            _=>throw new InvalidDataException("Native movement Init signature changed")}).ToArray();
        init.Invoke(provider,initArgs);
        float baselineHalf=(float)providerType.GetProperty("halfJumpDuration",flags)!.GetValue(provider)!;
        var movementType=main.GetType("BeatmapObjectSpawnMovementData",true)!;var movement=RuntimeHelpers.GetUninitializedObject(movementType);
        movementType.GetField("_startHalfJumpDurationInBeats",flags)!.SetValue(movement,4f);movementType.GetField("_maxHalfJumpDistance",flags)!.SetValue(movement,18f);
        var contextCtor=heck.GetType("Heck.Deserialize.DeserializedData",true)!.GetConstructors(flags).Single();
        var dictionaries=contextCtor.GetParameters().Select(p=>Activator.CreateInstance(p.ParameterType)!).ToArray();var context=contextCtor.Invoke(dictionaries);
        var wrapperType=noodle.GetType("NoodleExtensions.Managers.NoodleMovementDataProvider",true)!;var wrapper=RuntimeHelpers.GetUninitializedObject(wrapperType);
        foreach(var pair in new (string Field,object Value)[]{("_original",provider),("_deserializedData",context),("_movementData",movement),("_oneBeatDuration",60/bpm),("_noteJumpStartBeatOffset",jumpArgs[3]!), ("_noteJumpValueType",jumpArgs[2]!)})
            wrapperType.GetField(pair.Field,flags)!.SetValue(wrapper,pair.Value);
        var initObject=wrapperType.GetMethod("InitObject",flags)!;
        var noteCtor=noodle.GetType("NoodleExtensions.NoodleNoteData",true)!.GetConstructors(flags).Single();var parameters=noteCtor.GetParameters();
        var trackType=heck.GetType("Heck.Animation.Track",true)!;var registry=(IDictionary)Activator.CreateInstance(parameters[4].ParameterType)!;
        foreach(string name in children)registry[name]=Activator.CreateInstance(trackType,true)!;
        var calculate=core.GetType("CoreMathUtils",true)!.GetMethod("CalculateHalfJumpDurationInBeats")!;
        float Read(string name)=>(float)wrapperType.GetProperty(name,flags)!.GetValue(wrapper)!;
        var overlaps=new List<object>();var bombOverlaps=new List<object>();var failures=new List<object>();
        var frameProbe=new NoodlePlayerNoteFrameChecks.Probe();var frameResults=new JArray();int frameCases=0;
        int notes=0,bombs=0,boundBombs=0,unboundBombInside=0,unboundBombJump=0,unboundBombSpawn=0;
        int boundInside=0,boundOutside=0,unboundInside=0,unboundJump=0,unboundSpawn=0,failed=0,resets=0;
        foreach(var note in OracleBridge.GetItems(map).OfType<NoteData>())
        {
            var metadata=(IDictionary)note.GetType().GetProperty("customData")!.GetValue(note)!;
            if(metadata["NE_fake"] is true)continue;
            bool colored=(int)note.colorType is 0 or 1;
            if(!colored&&note.gameplayType.ToString()!="Bomb")throw new InvalidDataException("Unexpected non-colored clock object");
            var parsed=noteCtor.Invoke(new object[]{note,metadata,bpm,Activator.CreateInstance(parameters[3].ParameterType)!,registry,false,false});
            ((IDictionary)dictionaries[2])[note]=parsed;
            initObject.Invoke(wrapper,new object[]{note});
            float objectSpeed=metadata["noteJumpMovementSpeed"]==null?speed:Convert.ToSingle(metadata["noteJumpMovementSpeed"]);
            float objectOffset=metadata["noteJumpStartBeatOffset"]==null?selectedValue:Convert.ToSingle(metadata["noteJumpStartBeatOffset"]);
            if(!float.IsFinite(objectSpeed)||objectSpeed<=0||!float.IsFinite(objectOffset))throw new InvalidDataException("Invalid per-note clock override");
            float halfBeats=4;while(objectSpeed*(60/bpm)*halfBeats>18-.001f)halfBeats*=.5f;
            halfBeats=Math.Max(.25f,halfBeats+objectOffset);
            bool hasOverrides=metadata["noteJumpMovementSpeed"]!=null||metadata["noteJumpStartBeatOffset"]!=null;
            bool beatPolicy=policyMode==0||(hasOverrides&&updated);
            float expectedHalf=beatPolicy?halfBeats*(60/bpm):objectOffset,half=Read("halfJumpDuration"),ahead=Read("spawnAheadTime"),move=Read("moveDuration");
            float nativeHalf=beatPolicy?(float)calculate.Invoke(null,new object[]{4f,18f,objectSpeed,60/bpm,objectOffset})!*(60/bpm):objectOffset;
            if(Math.Abs(half-expectedHalf)>1e-5||Math.Abs(half-nativeHalf)>1e-5||Math.Abs(ahead-half-move)>1e-5)
            {failed++;if(failures.Count<12)failures.Add(new{kind="clock",note.beat,colored,objectSpeed,objectOffset,hasOverrides,expectedHalf,half,nativeHalf,ahead,move});}
            bool bound=metadata["track"] is string name?children.Contains(name):metadata["track"] is IEnumerable many&&many.Cast<object>().OfType<string>().Any(children.Contains);
            bool inside=note.beat>=startBeat&&note.beat<=endBeat;
            if(colored){if(bound){if(inside)boundInside++;else boundOutside++;}else if(inside)unboundInside++;}
            else{if(bound)boundBombs++;else if(inside)unboundBombInside++;}
            float spawn=note.time-ahead,jumpStart=note.time-half,jumpEnd=note.time+half;
            bool jumpOverlap=jumpStart<end&&jumpEnd>start,spawnOverlap=spawn<end&&jumpEnd>start;
            if(colored){if(!bound&&jumpOverlap)unboundJump++;if(!bound&&spawnOverlap)unboundSpawn++;}
            else{if(!bound&&jumpOverlap)unboundBombJump++;if(!bound&&spawnOverlap)unboundBombSpawn++;}
            if(!bound&&spawnOverlap)(colored?overlaps:bombOverlaps).Add(new{note.beat,note.time,objectSpeed,objectOffset,half,move,spawnBeat=spawn*bpm/60,jumpStartBeat=jumpStart*bpm/60,jumpEndBeat=jumpEnd*bpm/60,jumpOverlap});
            if(!bound&&spawnOverlap)
            {
                var frame=JObject.FromObject(frameProbe.Run(note,wrapper,half,start,bpm));
                failed+=(int)frame["failed"]!;frameCases+=(int)frame["cases"]!;frameResults.Add(frame);
            }
            ((IDictionary)dictionaries[2]).Remove(note);initObject.Invoke(wrapper,new object[]{note});
            if(Math.Abs(Read("halfJumpDuration")-baselineHalf)>1e-5)
            {failed++;if(failures.Count<12)failures.Add(new{kind="reset",note.beat,colored,baselineHalf,actual=Read("halfJumpDuration")});}resets++;
            if(colored)notes++;else bombs++;
        }
        if(notes!=((JArray)root["colorNotes"]!).Count||bombs!=((JArray)root["bombNotes"]!).Count)
            throw new InvalidDataException("Player clock real-note/bomb source count changed");
        var wallFactory=new NoodleClockOnlyWallData.Factory();
        int walls=0,boundWalls=0,unboundWalls=0,wallResets=0,wallFailures=0;
        var wallOverlaps=new List<object>();
        foreach(var wall in OracleBridge.GetItems(map).OfType<ObstacleData>())
        {
            var metadata=(IDictionary)wall.GetType().GetProperty("customData")!.GetValue(wall)!;
            if(metadata["NE_fake"] is true)continue;
            if(wall.duration<0)throw new InvalidDataException("Player wall clock probe requires nonnegative duration");
            string[] names=metadata["track"] is string one?new[]{one}:metadata["track"] is IEnumerable many?many.Cast<object>().OfType<string>().ToArray():Array.Empty<string>();
            foreach(string name in names)if(!registry.Contains(name))registry[name]=Activator.CreateInstance(trackType,true)!;
            var parsed=wallFactory.Create(wall,metadata,bpm,registry);((IDictionary)dictionaries[2])[wall]=parsed;
            initObject.Invoke(wrapper,new object[]{wall});
            float njs=metadata["noteJumpMovementSpeed"]==null?speed:Convert.ToSingle(metadata["noteJumpMovementSpeed"]);
            float value=metadata["noteJumpStartBeatOffset"]==null?selectedValue:Convert.ToSingle(metadata["noteJumpStartBeatOffset"]);
            if(!float.IsFinite(njs)||njs<=0||!float.IsFinite(value))throw new InvalidDataException("Invalid wall clock override");
            bool overridden=metadata["noteJumpMovementSpeed"]!=null||metadata["noteJumpStartBeatOffset"]!=null;
            float halfBeats=4;while(njs*(60/bpm)*halfBeats>18-.001f)halfBeats*=.5f;
            halfBeats=Math.Max(.25f,halfBeats+value);
            bool beats=policyMode==0||(overridden&&updated);
            float expected=beats?halfBeats*60/bpm:value;
            float nativeHalf=beats?(float)calculate.Invoke(null,new object[]{4f,18f,njs,60/bpm,value})!*60/bpm:value;
            float half=Read("halfJumpDuration"),ahead=Read("spawnAheadTime"),move=Read("moveDuration");
            if(Math.Abs(half-expected)>1e-5||Math.Abs(half-nativeHalf)>1e-5||Math.Abs(ahead-half-move)>1e-5)
            {wallFailures++;if(failures.Count<12)failures.Add(new{kind="wall-clock",wall.time,njs,value,expected,nativeHalf,half});}
            float spawn=wall.time-ahead,nominalEnd=wall.time+wall.duration+half;
            bool bound=names.Any(children.Contains),overlap=spawn<end&&nominalEnd>start;
            if(bound)boundWalls++;else if(overlap){unboundWalls++;if(wallOverlaps.Count<20)wallOverlaps.Add(new{wall.time,wall.duration,njs,value,spawnBeat=spawn*bpm/60,nominalEndBeat=nominalEnd*bpm/60});}
            ((IDictionary)dictionaries[2]).Remove(wall);initObject.Invoke(wrapper,new object[]{wall});
            if(Math.Abs(Read("halfJumpDuration")-baselineHalf)>1e-5)wallFailures++;wallResets++;walls++;
        }
        if(walls!=((JArray?)root["obstacles"])?.Count)throw new InvalidDataException("Player wall source count changed");
        failed+=wallFailures;
        var arcEvidence=JObject.FromObject(NoodlePlayerArcClockChecks.Run(map,provider,bpm,start,end,((JArray?)root["sliders"])?.Count??0));
        failed+=(int)arcEvidence["failed"]!;
        return new{notes,failed,failures,resets,bpm,speed,offset,startBeat,endBeat,nativeEventTime=start,nativeIntervalEnd=end,boundInside,boundOutside,unboundInside,unboundJump,unboundSpawn,overlaps,arcs=arcEvidence,
            walls=new{count=walls,bound=boundWalls,unboundSpawn=unboundWalls,resets=wallResets,failed=wallFailures,overlaps=wallOverlaps,
                scope="actual wall/base metadata constructors with Euler results replaced by identity only for clocks, actual Noodle InitObject overrides/reset versus independent/Core math; positive-duration conservative envelopes, bounded samples; no wall geometry/rotation/collider/despawn/physical admission proof"},
            noCutFrames=new{cases=frameCases,results=frameResults},
            bombs=new{count=bombs,bound=boundBombs,unboundInside=unboundBombInside,unboundJump=unboundBombJump,unboundSpawn=unboundBombSpawn,overlaps=bombOverlaps},
            policy=new{mode=policyMode==0?"normal":"fixed",playerOffset,fixedHalf,selectedValue,baselineHalf,updatedProvider=updated,minRelativeNoteJumpSpeed=0,standardSongMovement=true},
            scope="Actual jump selector, VariableMovementDataProvider.Init and Noodle InitObject overrides/reset versus independent halving and Core math. Colored real-note and bomb spawn-to-nominal-jump-end envelopes under the stated isolated policy; no actual cut/collision/despawn, pooling, player Transform, variable NJS or song-speed modifiers. No support admission."};
    }
}
