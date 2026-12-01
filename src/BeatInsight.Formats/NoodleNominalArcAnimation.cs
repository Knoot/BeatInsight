using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Object-local arc motion changes the rendered arc, not prepared note rows.
// This projection is for nominal note metrics only, never physical geometry.
internal static class NoodleNominalArcAnimation
{
    internal static bool Project(JObject root,int major,string characteristic,CancellationToken token=default)
    {
        if(major!=3||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows"))return false;
        if(root["sliders"] is not JArray arcs||arcs.Count==0)return false;
        if(!arcs.Any(a=>a is JObject&&a["customData"] is JObject data&&data["animation"] is JObject animation&&animation["offsetPosition"]!=null))return false;
        foreach(string key in new[]{"bombNotes","burstSliders","_sliders"})
            if(!NoodleStaticProfile.IsEmptyTrackValue(root[key]))return false;
        foreach(var container in new[]{root,root["customData"] as JObject,root["_customData"] as JObject})
        {
            if(container==null)continue;
            foreach(string key in new[]{"customEvents","_customEvents","fakeColorNotes","fakeBombNotes","fakeBurstSliders"})
                if(!NoodleStaticProfile.IsEmptyTrackValue(container[key]))return false;
            foreach(string key in new[]{"environment","_environment","materials","_materials"})
                if(container[key] is JContainer scenery&&scenery.Descendants().OfType<JProperty>()
                    .Any(p=>p.Name is ("track" or "_track")&&!NoodleStaticProfile.IsEmptyTrackValue(p.Value)))return false;
        }
        foreach(string key in new[]{"customData","_customData"})
            if(root[key]!=null&&root[key]!.Type!=JTokenType.Null&&root[key] is not JObject)return false;
        var remove=new List<JProperty>();bool animatedArc=false;
        Dictionary<string,JArray>? definitions=null;
        Dictionary<string,bool>? zeroDefinitions=null;
        bool Position(JObject animation,out bool alwaysZero)
        {
            alwaysZero=false;if(animation.Count!=1||animation["offsetPosition"] is not JToken points)return false;
            if(points.Type==JTokenType.String)
            {
                string name=(string)points!;
                if(zeroDefinitions!=null&&zeroDefinitions.TryGetValue(name,out alwaysZero))return true;
                try{definitions??=NoodlePositionDefinitions.Read(root["customData"]?["pointDefinitions"],3);}
                catch(NotSupportedException){return false;}
                if(!definitions.TryGetValue(name,out var resolved)||!NoodleVectorCurve.TryRead(resolved,out var namedCurve))return false;
                alwaysZero=namedCurve!.AlwaysZero;
                // Only this summary is needed for admission. Do not retain the
                // sampled arrays of every distinct definition until projection ends.
                (zeroDefinitions??=new Dictionary<string,bool>(StringComparer.Ordinal)).Add(name,alwaysZero);
                return true;
            }
            if(!NoodleVectorCurve.TryRead(points,out var inlineCurve))return false;
            alwaysZero=inlineCurve!.AlwaysZero;return true;
        }
        foreach(string collection in new[]{"colorNotes","sliders"})
        {
            if(root[collection]==null)continue;
            if(root[collection] is not JArray items)return false;
            foreach(var item in items)
            {
                token.ThrowIfCancellationRequested();
                if(item is not JObject||NoodleFakeData.IsFake(item,3))return false;
                if(item["customData"] is not JObject data)continue;
                if(!NoodleStaticProfile.IsEmptyTrackValue(data["track"]))return false;
                bool look=data["disableNoteLook"]?.Type==JTokenType.Boolean&&(bool)data["disableNoteLook"]!;
                bool gravity=data["disableNoteGravity"]?.Type==JTokenType.Boolean&&(bool)data["disableNoteGravity"]!;
                if(data["animation"] is not JObject animation)
                    continue;
                if(collection=="colorNotes")
                {
                    // Other notes keep their established validation path. Only
                    // settled position entry (optionally with visual opacity)
                    // is projected before the linked-note motion guard.
                    if(look||animation["offsetPosition"]==null||animation["localRotation"]!=null
                        ||!NoodleVisualEvents.IsNominalNoteEntryAnimation(animation,3))continue;
                    remove.Add(animation.Property("offsetPosition")!);
                    if(gravity)remove.Add(data.Property("disableNoteGravity")!);
                    continue;
                }
                if(look)return false;
                if(!Position(animation,out bool alwaysZero))
                {if(NoodleVisualEvents.IsGeometryNeutralAnimation(animation,3))continue;return false;}
                bool project=!alwaysZero||gravity;
                if(!project)continue;
                remove.Add(data.Property("animation")!);
                if(gravity)remove.Add(data.Property("disableNoteGravity")!);
                if(collection=="sliders")animatedArc=true;
            }
        }
        if(!animatedArc)return false;
        foreach(var property in remove)property.Remove();
        return true;
    }
}
