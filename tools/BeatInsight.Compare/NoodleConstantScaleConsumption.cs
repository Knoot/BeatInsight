using System.Reflection;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

// Parsing/interpolation evidence only; no Transform or collider execution.
static class NoodleConstantScaleConsumption
{
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,Func<JObject,float,BeatmapData> loadV3)
    {
        const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        using var logs=new NativePluginLogSession(noodle,AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Plugins/Heck.dll")));
        var type=noodle.GetType("NoodleExtensions.NoodleNoteData",true)!;var ctor=type.GetConstructors(flags).Single();
        var parameters=ctor.GetParameters();var helperType=noodle.GetType("NoodleExtensions.Animation.AnimationHelper",true)!;
        var offset=helperType.GetMethod("GetObjectOffset",flags)!;
        int cases=0,failed=0;var results=new List<object>();
        foreach(string version in new[]{"2.0.0","2.6.0"})foreach(float scale in new[]{.1f,.5f,2f})
        foreach(bool frame in new[]{false,true})foreach(bool mirror in new[]{false,true})foreach(int direction in new[]{1,8})
        {
            JArray values=new(scale,scale,scale);
            var root=JObject.Parse("""{"_notes":[{"_time":2,"_lineIndex":1,"_lineLayer":0,"_type":0,"_cutDirection":1}],"_events":[],"_obstacles":[]}""");
            root["_version"]=version;root["_notes"]![0]!["_cutDirection"]=direction;
            root["_notes"]![0]!["_customData"]=new JObject{["_animation"]=new JObject{["_scale"]=frame?new JArray{new JArray(scale,scale,scale,0)}:values}};
            var note=OracleBridge.GetItems(load(root,120)).OfType<NoteData>().Single();
            var metadata=note.GetType().GetProperty("customData")!.GetValue(note)!;
            logs.Clear();
            var parsed=ctor.Invoke(new object[]{note,metadata,120f,Activator.CreateInstance(parameters[3].ParameterType)!,Activator.CreateInstance(parameters[4].ParameterType)!,true,mirror});
            if(logs.Messages.Count>0)throw new InvalidDataException(string.Join("\n",logs.Messages));
            var animation=type.GetProperty("AnimationObject",flags)!.GetValue(parsed);
            var helper=Activator.CreateInstance(helperType,flags,null,new object[]{mirror},null)!;
            foreach(float time in new[]{-.5f,0,.25f,.5f,1,2})
            {
                var args=new object?[offset.GetParameters().Length];args[0]=animation;args[2]=time;offset.Invoke(helper,args);
                bool pass=args[5] is Vector3 value&&Math.Abs(Math.Abs(value.x)-scale)<.000001f&&Math.Abs(value.y-scale)<.000001f&&Math.Abs(value.z-scale)<.000001f
                    &&args[3]==null&&args[4]==null&&args[6]==null&&args[7]==null&&args[8]==null&&args[9]==null;
                cases++;if(!pass)failed++;
                results.Add(new{version,scale,frame,mirror,direction,time,actual=args[5] is Vector3 v?new[]{v.x,v.y,v.z}:null,pass});
            }
        }
        foreach(int form in new[]{0,1,2,3})foreach(bool mirror in new[]{false,true})foreach(int direction in new[]{1,8})
        {
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":1,"y":0,"c":0,"d":1}],"bombNotes":[],"sliders":[],"burstSliders":[],"obstacles":[]}""");
            float end=form==2?.5f:1;
            JArray scale=form==0?new JArray(.2,.7,.7):form==1?new JArray{new JArray(.2,.7,.7,0)}
                :new JArray(new JArray(.2,.7,.7,0),new JArray(.7,.7,.7,end));
            root["colorNotes"]![0]!["d"]=direction;root["colorNotes"]![0]!["customData"]=new JObject{["animation"]=new JObject{["scale"]=scale}};
            var note=OracleBridge.GetItems(loadV3(root,120)).OfType<NoteData>().Single();
            var metadata=note.GetType().GetProperty("customData")!.GetValue(note)!;logs.Clear();
            var parsed=ctor.Invoke(new object[]{note,metadata,120f,Activator.CreateInstance(parameters[3].ParameterType)!,Activator.CreateInstance(parameters[4].ParameterType)!,false,mirror});
            if(logs.Messages.Count>0)throw new InvalidDataException(string.Join("\n",logs.Messages));
            var animation=type.GetProperty("AnimationObject",flags)!.GetValue(parsed);var helper=Activator.CreateInstance(helperType,flags,null,new object[]{mirror},null)!;
            foreach(float time in new[]{-.5f,0,.125f,.25f,.5f,.75f,1,2})
            {
                float expectedX=form<2?.2f:.2f+.5f*Math.Clamp(time/end,0,1);
                var args=new object?[offset.GetParameters().Length];args[0]=animation;args[2]=time;offset.Invoke(helper,args);
                bool pass=args[5] is Vector3 value&&Math.Abs(Math.Abs(value.x)-expectedX)<.000001f&&Math.Abs(value.y-.7f)<.000001f&&Math.Abs(value.z-.7f)<.000001f
                    &&args[3]==null&&args[4]==null&&args[6]==null&&args[7]==null&&args[8]==null&&args[9]==null;
                cases++;if(!pass)failed++;results.Add(new{version="3.3.0",form,mirror,direction,time,expectedX,actual=args[5] is Vector3 v?new[]{v.x,v.y,v.z}:null,pass});
            }
        }
        return new{cases,failed,results,scope="Actual NoodleNoteData v2/v3 constructor and AnimationHelper sampling: positive constant/raw or single-frame-zero scales, plus v3 two-frame linear nonuniform scales ending at 0.5 or 1. Absolute X magnitude checked under mirror; no signed physical pose, Transform, cut direction or collider proof."};
    }
}
