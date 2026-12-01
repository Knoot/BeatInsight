using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

static class NoodleArcDataIsolationChecks
{
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Zenject.dll"));
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var helperType=noodle.GetType("NoodleExtensions.Animation.AnimationHelper",true)!;
        var offset=helperType.GetMethod("GetObjectOffset",flags)!;
        int failed=0,samples=0,sharedCurveCases=0;var results=new List<object>();
        foreach(bool named in new[]{false,true})foreach(bool animatedNote in new[]{false,true})foreach(bool sameCurve in new[]{false,true})foreach(bool mirror in new[]{false,true})
        {
            var arcPoints=JArray.Parse("[[2,4,1,0],[0,0,0,0.3]]");
            var notePoints=sameCurve?(JArray)arcPoints.DeepClone():JArray.Parse("[[-2,-1,0,0],[0,0,0,0.3]]");
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{}}],"sliders":[{"b":2,"x":0,"y":0,"c":0,"d":1,"tb":4,"tx":1,"ty":1,"tc":0,"customData":{}}],"customData":{}}""");
            root["customData"]!["pointDefinitions"]=new JObject{["arc"]=arcPoints.DeepClone(),["note"]=notePoints.DeepClone()};
            root["sliders"]![0]!["customData"]!["animation"]=new JObject{["offsetPosition"]=named?new JValue("arc"):arcPoints.DeepClone()};
            if(animatedNote)root["colorNotes"]![0]!["customData"]!["animation"]=new JObject{["offsetPosition"]=named?new JValue(sameCurve?"arc":"note"):notePoints.DeepClone()};
            string before=root.ToString();var map=load(root,120);var captured=new Dictionary<string,object>();
            var evidence=JObject.FromObject(HeckMapChecks.Run(gameRoot,map,120,leftHanded:mirror,capture:(id,data)=>captured.Add(id,data)));
            var context=captured["NoodleExtensions"];
            var objects=(IDictionary)context.GetType().GetProperty("ObjectCustomDatas",flags)!.GetValue(context)!;
            var items=OracleBridge.GetItems(map).ToArray();var note=objects[items.OfType<NoteData>().Single()]!;var arc=objects[items.OfType<SliderData>().Single()]!;
            object? Animation(object data)=>data.GetType().GetProperty("AnimationObject",flags)!.GetValue(data);
            object? Curve(object? animation)=>animation?.GetType().GetProperty("LocalPosition",flags)!.GetValue(animation);
            bool EmptyTracks(object data)=>data.GetType().GetProperty("Track",flags)!.GetValue(data) is not IEnumerable tracks||!tracks.Cast<object>().Any();
            var noteAnimation=Animation(note);var arcAnimation=Animation(arc);
            bool shared=noteAnimation!=null&&ReferenceEquals(Curve(noteAnimation),Curve(arcAnimation));if(shared)sharedCurveCases++;
            var helper=Activator.CreateInstance(helperType,flags,null,new object[]{mirror},null)!;
            Vector3? Read(object data,float time)
            {
                object?[] args={Animation(data),data.GetType().GetProperty("Track",flags)!.GetValue(data),time,null,null,null,null,null,null,null};offset.Invoke(helper,args);
                if(args.Skip(4).Any(v=>v!=null))throw new InvalidDataException("Isolation fixture produced a non-position output");
                return (Vector3?)args[3];
            }
            bool pass=(int)evidence["failed"]! ==0&&!ReferenceEquals(note,arc)&&arcAnimation!=null
                &&Curve(arcAnimation)!=null&&(animatedNote?noteAnimation!=null&&Curve(noteAnimation)!=null&&!ReferenceEquals(noteAnimation,arcAnimation):noteAnimation==null)&&EmptyTracks(note)&&EmptyTracks(arc);
            foreach(float noteTime in new[]{.1f,.5f})
            {
                var expected=Read(note,noteTime);
                pass&=expected.HasValue==animatedNote;
                foreach(float arcTime in new[]{-1f,0f,.25f,.75f,2f})
                {var value=Read(arc,arcTime);pass&=value.HasValue&&Nullable.Equals(expected,Read(note,noteTime));samples++;}
            }
            pass&=before==root.ToString();if(!pass)failed++;
            results.Add(new{named,animatedNote,sameCurve,mirror,sharedCurve=shared,pass});
        }
        return new{cases=results.Count,samples,sharedCurveCases,failed,results,menuAdmissionChanged=false,
            scope="Actual custom loader and Heck/Noodle/Chroma manager context ownership, real note/arc AnimationObject construction and helper interleaving, inline/named/shared point definition and both hands; no Track assignment. Source unchanged. No live Transform, runtime Note Init, shared Track or scene lifecycle proof."};
    }
}
