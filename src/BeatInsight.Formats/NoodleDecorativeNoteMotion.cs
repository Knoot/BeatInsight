using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Only fake colored notes/bombs lose known motion metadata in the working copy.
// Keep their row coordinates and fake identity; all real objects remain validated.
internal static class NoodleDecorativeNoteMotion
{
    internal static bool Project(JObject root,int major,string characteristic)
    {
        if(major!=3||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows")
            ||!NoodleStaticProfile.IsEmptyTrackValue(root["burstSliders"])
            ||root["colorNotes"] is not JArray notes)return false;
        if(root["bombNotes"]!=null&&root["bombNotes"]!.Type!=JTokenType.Null
            &&(root["bombNotes"] is not JArray bombs||bombs.Any(b=>b is not JObject||!NoodleFakeData.IsFake(b,3))))return false;
        bool dynamicTracks=false;
        foreach(var scope in new[]{root,root["customData"] as JObject,root["_customData"] as JObject})
            if(scope!=null&&new[]{"environment","_environment"}.Any(k=>!NoodleStaticProfile.IsEmptyTrackValue(scope[k])))dynamicTracks=true;
        foreach(string customKey in new[]{"customData","_customData"})foreach(string eventKey in new[]{"customEvents","_customEvents"})
            if(root[customKey] is JObject custom&&!NoodleStaticProfile.IsEmptyTrackValue(custom[eventKey])
                &&!(customKey=="customData"&&eventKey=="customEvents"&&custom[eventKey] is JArray events&&NoodleVisualEvents.IsVisual(events,3)))dynamicTracks=true;
        var removed=new List<JProperty>();bool requiresProjection=false;
        foreach(var note in notes.Concat((root["bombNotes"] as JArray)??new JArray()))
        {
            if(note is not JObject)return false;
            if(!NoodleFakeData.IsFake(note,3)||note["customData"] is not JObject data)continue;
            foreach(var property in data.Properties())
            {
                string key=property.Name;
                if(key=="track")
                {
                    try{NoodleStaticProfile.ValidateTrackAssignment(property.Value,true);}catch(NotSupportedException){return false;}
                    requiresProjection|=dynamicTracks&&!NoodleStaticProfile.IsEmptyTrackValue(property.Value);
                }
                else if(key=="animation")
                {
                    if(property.Value is not JObject animation||animation.Properties().Any(p=>p.Name is not
                        ("offsetPosition" or "definitePosition" or "offsetWorldRotation" or "localRotation" or "scale" or "dissolve" or "dissolveArrow" or "interactable" or "time" or "color")
                        ||p.Value.Type is not (JTokenType.Array or JTokenType.String)))return false;
                    requiresProjection|=!NoodleVisualEvents.IsGeometryNeutralAnimation(property.Value,major);
                }
                else if(key is "worldRotation" or "localRotation" or "size")
                {
                    if(property.Value is not JArray {Count:3} values||values.Any(v=>v.Type is not (JTokenType.Float or JTokenType.Integer)
                        ||!float.IsFinite((float)v)||Math.Abs((float)v)>1000000))return false;
                    requiresProjection=true;
                }
                else if(key is "disableNoteGravity" or "disableNoteLook" or "_disableNoteGravity" or "_disableNoteLook" or "uninteractable")
                {
                    if(property.Value.Type is not (JTokenType.Boolean or JTokenType.Null))return false;
                    requiresProjection|=key.StartsWith("_",StringComparison.Ordinal)||key!="uninteractable"&&property.Value.Type==JTokenType.Boolean&&(bool)property.Value;
                }
                else continue;
                removed.Add(property);
            }
        }
        if(!requiresProjection)return false;
        foreach(var property in removed)property.Remove();
        return true;
    }
}
