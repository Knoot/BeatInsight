using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

static class NoodleArcMapClockChecks
{
    internal static object Run(string gameRoot,string inventory,
        Func<SliderData,object,object,float,bool,(float Clock,Vector3? Offset)> sample)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        if(Comparison.HashFile(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"))!="A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E")throw new InvalidDataException("Arc map provider assembly changed");
        string heckHash=Comparison.HashFile(Path.Combine(gameRoot,"Plugins/Heck.dll"));
        if(heckHash is not ("B34D376D364D0F94ED4B53147C9DEDE1E4A9FE77880EA76B2EB0BA72B2A91DE4" or "9E5163F09E122713543FB69F89799D1121FB712820E6B4350F7A30C5D790793C"))throw new InvalidDataException("Arc map easing provider changed");
        var profile=heckHash=="B34D376D364D0F94ED4B53147C9DEDE1E4A9FE77880EA76B2EB0BA72B2A91DE4"?NoodleEasingProfile.Normalized:NoodleEasingProfile.Classic;
        var main=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"));
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var custom=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="CustomJSONData");
        var metadataType=custom.GetType("CustomJSONData.CustomBeatmap.CustomData",true)!;
        var selector=main.GetType("BeatmapObjectSpawnControllerHelpers",true)!.GetMethod("GetNoteJumpValues")!;
        var settingsType=selector.GetParameters()[0].ParameterType;
        var providerType=main.GetType("VariableMovementDataProvider",true)!;
        var init=providerType.GetMethod("Init",flags)!;
        var ctor=noodle.GetType("NoodleExtensions.NoodleSliderData",true)!.GetConstructors(flags).Single();
        object? Convert(JToken token)=>token switch
        {
            JArray array=>array.Select(Convert).ToList(),JObject obj=>Metadata(obj),
            _=>token.Type switch{JTokenType.Null=>null,JTokenType.String=>(string)token!,JTokenType.Boolean=>(bool)token,
                JTokenType.Integer or JTokenType.Float=>(object)(float)token,_=>throw new InvalidDataException("Unsupported arc fixture metadata")}
        };
        object Metadata(JObject source)
        {
            var data=(IDictionary)Activator.CreateInstance(metadataType)!;
            foreach(var property in source.Properties())data[property.Name]=Convert(property.Value);
            return data;
        }
        int cases=0,failed=0;var results=new List<object>();
        foreach(var request in JArray.Parse(File.ReadAllText(inventory)).Select(t=>t.ToObject<MapCase>()!))
        {
            string file=LocalMap.SafePath(request.Folder,request.File),json=File.ReadAllText(file);
            var root=JObject.Parse(json);var info=LocalMap.Info(request.Folder);
            float bpm=(float)(info["_beatsPerMinute"]??info["audio"]!["bpm"]!);
            if(!float.IsFinite(bpm)||bpm<=0||root["version"]?.Type!=JTokenType.String||!root["version"]!.ToString().StartsWith("3.",StringComparison.Ordinal)
                ||new[]{"bpmEvents","njsEvents","burstSliders"}.Any(k=>root[k]!=null&&root[k] is not JArray {Count:0}))throw new InvalidDataException("Arc map clock fixture requires fixed v3 timing without chains");
            var selected=info["_difficultyBeatmapSets"]!.SelectMany(s=>s["_difficultyBeatmaps"]!.Select(d=>(Set:s,Data:d)))
                .Single(p=>(string?)p.Set["_beatmapCharacteristicName"]==request.Characteristic&&(string?)p.Data["_difficulty"]==request.Difficulty&&(string?)p.Data["_beatmapFilename"]==request.File).Data;
            float speed=(float)selected["_noteJumpMovementSpeed"]!,mapOffset=(float?)selected["_noteJumpStartBeatOffset"]??0;
            var sliders=OracleBridge.GetItems(GameLoader.Load(gameRoot,json,bpm)).OfType<SliderData>().OrderBy(s=>s.time).ToArray();
            var raw=((JArray)root["sliders"]!).OrderBy(s=>(float)s["b"]!).ToArray();
            if(sliders.Length!=raw.Length)throw new InvalidDataException("Arc fixture loader count changed");
            for(int i=0;i<raw.Length;i++)
            {
                if(raw[i]["customData"] is not JObject data||data["animation"]?["offsetPosition"] is not JToken points)continue;
                if(!NoodleVectorCurve.TryRead(points,out var curve))throw new InvalidDataException("Unsupported arc fixture curve");
                var parameters=ctor.GetParameters();
                var parsed=ctor.Invoke(new[]{(object)sliders[i],Metadata(data),bpm,Activator.CreateInstance(parameters[3].ParameterType)!,Activator.CreateInstance(parameters[4].ParameterType)!,false,false});
                float? parsedSpeed=(float?)parsed.GetType().GetProperty("Njs",flags)!.GetValue(parsed);
                float? parsedOffset=(float?)parsed.GetType().GetProperty("SpawnOffset",flags)!.GetValue(parsed);
                if(parsedSpeed!=(float?)data["noteJumpMovementSpeed"]||parsedOffset!=(float?)data["noteJumpStartBeatOffset"])throw new InvalidDataException("Arc per-object jump metadata parsing changed");
                foreach(var snapshot in new[]{new JumpSettingsSnapshot(0,0,.5f,true),new JumpSettingsSnapshot(1,0,.25f,true),new JumpSettingsSnapshot(1,0,.5f,true),new JumpSettingsSnapshot(1,0,1f,true),new JumpSettingsSnapshot(1,0,1.5f,true)})
                {
                    var settings=RuntimeHelpers.GetUninitializedObject(settingsType);
                    settingsType.GetField("_noteJumpDurationTypeSettings",flags)!.SetValue(settings,Enum.ToObject(settingsType.GetProperty("noteJumpDurationTypeSettings",flags)!.PropertyType,snapshot.Policy));
                    settingsType.GetField("_noteJumpStartBeatOffset",flags)!.SetValue(settings,snapshot.PlayerBeatOffset);
                    settingsType.GetField("_noteJumpFixedDuration",flags)!.SetValue(settings,snapshot.FixedHalfJumpSeconds);
                    object?[] selection={settings,mapOffset,null,null};selector.Invoke(null,selection);
                    var provider=RuntimeHelpers.GetUninitializedObject(providerType);
                    var headField=providerType.GetField("_playerTransforms",flags)!;headField.SetValue(provider,RuntimeHelpers.GetUninitializedObject(headField.FieldType));
                    var args=init.GetParameters().Select(p=>p.Name switch{
                        "startHalfJumpDurationInBeats"=>(object)4f,"maxHalfJumpDistance"=>18f,"noteJumpMovementSpeed"=>speed,"bpm"=>bpm,"minRelativeNoteJumpSpeed"=>0f,
                        "noteJumpValueType"=>selection[2]!,"noteJumpValue"=>selection[3]!,"centerPosition"=>Vector3.zero,"forwardVector"=>Vector3.forward,
                        _=>throw new InvalidDataException("Arc provider Init changed")}).ToArray();
                    init.Invoke(provider,args);
                    float jump=(float)providerType.GetProperty("jumpDuration",flags)!.GetValue(provider)!;
                    var own=WallJumpMovement.Resolve(snapshot,bpm,speed,mapOffset);
                    if(Math.Abs(jump-own.JumpSeconds)>1e-5)throw new InvalidDataException("Real arc provider/model duration mismatch");
                    foreach(bool mirror in new[]{false,true})foreach(bool tail in new[]{false,true})
                    {
                        float song=tail?sliders[i].tailTime:sliders[i].time;
                        var actual=sample(sliders[i],parsed,provider,song,mirror);
                        float expectedClock=Math.Max((song-(sliders[i].time-jump*.5f))/(jump*.75f+sliders[i].tailTime-sliders[i].time),0);
                        var expected=curve!.At(expectedClock,profile);
                        bool pass=Math.Abs(actual.Clock-expectedClock)<1e-6&&actual.Offset is Vector3 value
                            &&Math.Abs(value.x-(mirror?-expected.X:expected.X)*.6f)<1e-5&&Math.Abs(value.y-expected.Y*.6f)<1e-5&&Math.Abs(value.z-expected.Z*.6f)<1e-5;
                        cases++;if(!pass)failed++;
                        results.Add(new{name=Path.GetFileName(request.Folder),request.Difficulty,index=i,mapSha256=Comparison.Hash(json),snapshot.Policy,snapshot.PlayerBeatOffset,snapshot.FixedHalfJumpSeconds,
                            mapSpeed=speed,mapOffset,objectSpeed=parsedSpeed,objectOffset=parsedOffset,jump,mirror,tail,
                            actual.Clock,offset=actual.Offset is Vector3 v?new[]{v.x,v.y,v.z}:null,settled=curve.IsSettledZeroAt(actual.Clock-.00001f),pass});
                    }
                }
            }
            if(json!=File.ReadAllText(file))throw new InvalidDataException("Arc fixture source changed");
        }
        if(cases==0)throw new InvalidDataException("No real arc clock fixtures");
        return new{cases,failed,results,menuAdmissionChanged=false,
            scope="Actual shared provider selector/Init, real saved arc metadata constructor, original SliderUpdate clock and AnimationHelper. Explicit settings matrix, not live user settings. Stop before downstream pose writes; no arc collision or production admission."};
    }
}
