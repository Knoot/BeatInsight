using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Only an unshared bomb track with no event writes is detached in a working copy.
internal static class NoodleInertBombTracks
{
    static bool Number(JToken? v,double min,double max)=>v!=null&&v.Type is (JTokenType.Integer or JTokenType.Float)
        &&double.IsFinite((double)v)&&(double)v>=min&&(double)v<=max;
    static bool Names(JToken value,out string[] names)
    {
        names=Array.Empty<string>();
        if(NoodleStaticProfile.IsEmptyTrackValue(value))return true;
        if(value.Type==JTokenType.String&&!string.IsNullOrEmpty((string?)value)){names=new[]{(string)value!};return true;}
        if(value is JArray a&&a.All(n=>n.Type==JTokenType.String&&!string.IsNullOrEmpty((string?)n)))
        {names=a.Select(n=>(string)n!).ToArray();return true;}
        return false;
    }
    static bool Bomb(JObject bomb,out JProperty? track)
    {
        track=null;
        if(bomb.Properties().Any(p=>p.Name is not ("b" or "x" or "y" or "customData"))||!Number(bomb["b"],0,1000000)
            ||bomb["customData"] is not JObject data||NoodleFakeData.IsFake(bomb,3))return false;
        foreach(string axis in new[]{"x","y"})if(bomb[axis]!=null&&(bomb[axis]!.Type!=JTokenType.Integer||!Number(bomb[axis],-1000000,1000000)))return false;
        if(data["track"]?.Type!=JTokenType.String||string.IsNullOrEmpty((string?)data["track"]))return false;
        foreach(var p in data.Properties())
        {
            if(p.Name=="track")continue;
            if(p.Name=="coordinates"&&p.Value is JArray {Count:2} xy&&xy.All(v=>Number(v,-1000000,1000000)))continue;
            if(p.Name=="noteJumpMovementSpeed"&&Number(p.Value,.000001,1000000))continue;
            if(p.Name=="noteJumpStartBeatOffset"&&Number(p.Value,-1000000,1000000))continue;
            if(p.Name=="color"&&p.Value is JArray {Count:4} color&&color.All(v=>Number(v,-1000000,1000000)))continue;
            if(p.Name=="NE_fake"&&p.Value.Type==JTokenType.Boolean&&!(bool)p.Value)continue;
            return false;
        }
        track=data.Property("track");return true;
    }
    internal static bool Project(JObject root,int major,string characteristic,CancellationToken token)
    {
        if(major!=3||(string?)root["version"]!="3.3.0"||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows")
            ||root["bombNotes"] is not JArray {Count:>0} bombs||root["customData"] is not JObject custom
            ||!NoodleStaticProfile.IsEmptyTrackValue(root["_customData"])||!NoodleStaticProfile.IsEmptyTrackValue(root["environment"])
            ||!NoodleStaticProfile.IsEmptyTrackValue(root["_environment"])||!NoodleStaticProfile.IsEmptyTrackValue(custom["_customEvents"])
            ||!NoodleStaticProfile.IsEmptyTrackValue(custom["_environment"])||!NoodleStaticProfile.IsEmptyTrackValue(root["burstSliders"]))return false;
        if(custom["customEvents"] is not JArray events)return false;
        if(custom["environment"]!=null&&custom["environment"]!.Type!=JTokenType.Null&&custom["environment"] is not JArray)return false;
        if(custom["environment"] is JArray environment&&environment.Any(e=>e is not JObject))return false;
        if(custom["environment"] is not JArray {Count:>0}&&!events.Any(e=>e is JObject&&e["t"]?.Type==JTokenType.String&&(string)e["t"]! =="AssignTrackParent"))return false;
        foreach(var item in events)
        {
            token.ThrowIfCancellationRequested();
            if(item is not JObject ev||ev.Properties().Any(p=>p.Name is not ("b" or "t" or "d"))
                ||!Number(ev["b"],0,1000000)||ev["t"]?.Type!=JTokenType.String||ev["d"] is not JObject data)return false;
            string type=(string)ev["t"]!;
            if(type is not ("AnimateTrack" or "AssignPathAnimation" or "AssignTrackParent"))return false;
            if(data.Count==0)continue;
            if(type=="AssignTrackParent")
            {
                if(data.Properties().Any(p=>p.Name is not ("parentTrack" or "childrenTracks" or "worldPositionStays"))
                    ||data["parentTrack"]?.Type!=JTokenType.String||!Names(data["parentTrack"]!,out var parent)||parent.Length!=1
                    ||data["childrenTracks"]==null||!Names(data["childrenTracks"]!,out var children)||children.Length==0
                    ||data["worldPositionStays"]!=null&&data["worldPositionStays"]!.Type!=JTokenType.Boolean)return false;
            }
            else if(data["track"]==null||!Names(data["track"]!,out var targets)||targets.Length==0
                ||data.Properties().Any(p=>p.Name is not ("track" or "duration" or "easing" or "repeat" or "position" or "localPosition"
                    or "offsetPosition" or "rotation" or "localRotation" or "offsetWorldRotation" or "scale" or "dissolve" or "dissolveArrow"
                    or "color" or "time" or "interactable" or "definitePosition" or "height" or "startY" or "attenuation" or "offset")))return false;
        }
        var candidates=new Dictionary<JProperty,string>();
        foreach(var item in bombs)
        {token.ThrowIfCancellationRequested();if(item is JObject bomb&&Bomb(bomb,out var track))candidates.Add(track!,track!.Value.Value<string>()!);}
        if(candidates.Count==0)return false;
        var excluded=new HashSet<string>(StringComparer.Ordinal);
        foreach(var property in root.Descendants().OfType<JProperty>())
        {
            token.ThrowIfCancellationRequested();
            if(property.Name is not ("track" or "_track" or "parentTrack" or "childrenTracks" or "_parentTrack" or "_childrenTracks")||candidates.ContainsKey(property))continue;
            if(!Names(property.Value,out var names))return false;
            excluded.UnionWith(names);
        }
        var accepted=candidates.Where(p=>!excluded.Contains(p.Value)).Select(p=>p.Key).ToArray();
        foreach(var property in accepted)property.Remove();
        return accepted.Length>0;
    }
}
