using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

static class NoodleV2SavedEventChecks
{
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Zenject.dll"));
        int failed=0,parsedEvents=0,curveChecks=0;var results=new List<object>();
        foreach(string version in new[]{"2.2.0","2.6.0"})foreach(float bpm in new[]{90f,180f})
        foreach(bool change in new[]{false,true})foreach(bool named in new[]{false,true})
        foreach(bool multiple in new[]{false,true})foreach(bool reverse in new[]{false,true})foreach(bool shadow in new[]{false,true})
        {
            var curve=JArray.Parse("[[1,2,3,0],[3,4,5,1]]");
            JToken target=multiple?new JArray("first","second"):new JValue("first");
            JObject Event(float beat,string type,bool scalar=false)=>new(){["_time"]=beat,["_type"]=type,
                ["_data"]=new JObject{["_track"]=target.DeepClone(),["_duration"]=2.5f,["_easing"]="easeOutCubic",
                    [scalar?"_dissolve":"_position"]=scalar?new JArray(.25f):named?new JValue("motion"):curve.DeepClone()}};
            var events=new JArray(Event(4,"AnimateTrack"),Event(1,"AssignPathAnimation"),Event(1,"AnimateTrack",true));
            if(reverse)events=new JArray(events.Reverse().Select(e=>e.DeepClone()));
            if(shadow)foreach(var ev in events)
            {
                ev["t"]="UnsupportedShadowType";ev["b"]=99;
                ev["_data"]!["track"]="shadow";ev["_data"]!["duration"]=99;
                ev["_data"]!["offsetPosition"]=new JArray(9,9,9);
            }
            var root=new JObject{["_version"]=version,["_notes"]=new JArray(new JObject{["_time"]=2,["_lineIndex"]=1,["_lineLayer"]=0,["_type"]=0,["_cutDirection"]=1}),
                ["_obstacles"]=new JArray(),["_sliders"]=new JArray(),
                ["_events"]=change?new JArray(new JObject{["_time"]=2,["_type"]=100,["_value"]=bpm*1.5f,["_floatValue"]=bpm*1.5f}):new JArray(),
                ["_customData"]=new JObject{["_customEvents"]=events,["_pointDefinitions"]=new JArray(new JObject{["_name"]="motion",["_points"]=curve.DeepClone()})}};
            root["_notes"]![0]!["_customData"]=new JObject{["_track"]=target.DeepClone()};
            string before=root.ToString();var map=load(root,bpm);
            var captured=new Dictionary<string,object>();IDictionary? tracks=null;
            var evidence=JObject.FromObject(HeckMapChecks.Run(gameRoot,map,bpm,capture:(id,data)=>captured.Add(id,data),captureTracks:data=>tracks=data));
            var loaded=((IEnumerable)map.GetType().GetProperty("customEventDatas",flags)!.GetValue(map)!).Cast<object>().ToArray();
            var registered=(IDictionary)captured["Heck"].GetType().GetProperty("CustomEventCustomDatas",flags)!.GetValue(captured["Heck"])!;
            bool pass=loaded.Length==3&&before==root.ToString()
                &&tracks!=null&&tracks.Contains("first")&&(!multiple||tracks.Contains("second"));
            if(shadow)
                pass&=(int)evidence["failed"]! ==6&&(int)evidence["structuralFailed"]! ==0&&registered.Count==0
                    &&evidence["errors"] is JArray {Count:6} errors
                    &&errors.Count(e=>e.ToString().StartsWith("Could not parse custom data for custom event [",StringComparison.Ordinal))==3
                    &&errors.Count(e=>e.ToString().StartsWith("System.InvalidOperationException: Could not find alias for [offsetPosition].",StringComparison.Ordinal))==2
                    &&errors.Count(e=>e.ToString().StartsWith("System.InvalidOperationException: Could not find path alias for [offsetPosition].",StringComparison.Ordinal))==1;
            else pass&=(int)evidence["failed"]! ==0&&registered.Count==3;
            var loadedTimes=loaded.Select(e=>(float)e.GetType().GetProperty("time",flags)!.GetValue(e)!).ToArray();
            var loadedKinds=loaded.Select(e=>(string)e.GetType().GetProperty("eventType",flags)!.GetValue(e)!).ToArray();
            var expectedKinds=events.OrderBy(e=>(float)e["_time"]!).Select(e=>(string)e["_type"]!).ToArray();
            pass&=loadedTimes.SequenceEqual(loadedTimes.Order())&&loadedKinds.SequenceEqual(expectedKinds)&&!tracks!.Contains("shadow");
            var times=new List<float>();int infosCount=0;
            foreach(DictionaryEntry entry in registered)
            {
                var ev=entry.Key;var parsed=entry.Value!;
                float time=(float)ev.GetType().GetProperty("time",flags)!.GetValue(ev)!;times.Add(time);
                float late=change?2*60/bpm+2*60/(bpm*1.5f):4*60/bpm;
                pass&=Math.Abs(time-60/bpm)<1e-5||Math.Abs(time-late)<1e-5;
                pass&=(float)parsed.GetType().GetProperty("Duration",flags)!.GetValue(parsed)! ==2.5f
                    &&parsed.GetType().GetProperty("Easing",flags)!.GetValue(parsed)!.ToString()=="easeOutCubic";
                var infos=((IEnumerable)parsed.GetType().GetProperty("CoroutineInfos",flags)!.GetValue(parsed)!).Cast<object>().ToArray();
                infosCount+=infos.Length;
                foreach(var info in infos)
                {
                    var track=info.GetType().GetProperty("Track",flags)!.GetValue(info)!;
                    pass&=tracks!=null&&tracks.Values.Cast<object>().Any(t=>ReferenceEquals(track,t));
                    var point=info.GetType().GetProperty("PointDefinition",flags)!.GetValue(info)!;
                    var value=point.GetType().GetMethods(flags).Single(m=>m.Name=="Interpolate"&&m.GetParameters().Length==1).Invoke(point,new object[]{.5f});
                    pass&=value is float scalar?Math.Abs(scalar-.25f)<1e-5:value is Vector3 v&&v.x==2&&v.y==3&&v.z==4;
                    curveChecks++;
                }
                parsedEvents++;
            }
            int targets=multiple?2:1;
            pass&=shadow?infosCount==0:infosCount==targets*4&&times.Count(t=>Math.Abs(t-60/bpm)<1e-5)==2;
            if(!pass)failed++;
            results.Add(new{version,bpm,change,named,multiple,reverse,shadow,events=loaded.Length,infosCount,times,loadedTimes,loadedKinds,pass,evidence});
        }
        return new{cases=results.Count,parsedEvents,curveChecks,failed,results,menuAdmissionChanged=false,
            scope="Actual v2 saved JSON loader and installed custom converter, Heck/Noodle/Chroma manager, registered aliases, inline/named curves and shared tracks. Both v2 pre-conversion versions and controlled BPM change. Input untouched. No event dispatch, callback frame ordering, live copy patches or Unity lifecycle."};
    }
}
