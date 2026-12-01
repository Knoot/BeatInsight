using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// World orientation does not alter the nominal time/color/cut-direction stream.
// This projection supplies no physical first-note tilt or wall geometry.
internal static class NoodleNominalWorldRotation
{
    internal static bool Project(JObject root,int major,string characteristic)
    {
        if(major!=3||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows"))return false;
        if(new[]{"_rotationEvents","_events","events","bombNotes","burstSliders"}
            .Any(k=>!NoodleStaticProfile.IsEmptyTrackValue(root[k])))return false;
        bool sceneRotation=false;
        if(root["rotationEvents"]!=null&&root["rotationEvents"]!.Type!=JTokenType.Null)
        {
            if(root["rotationEvents"] is not JArray events)return false;
            sceneRotation=events.Count>0;
            bool Number(JToken? value,double min,double max)=>value==null||value.Type is (JTokenType.Integer or JTokenType.Float)
                &&double.IsFinite((double)value)&&(double)value>=min&&(double)value<=max;
            foreach(var item in events)
                if(item is not JObject ev||ev.Properties().Any(p=>p.Name is not ("b" or "e" or "r"))
                    ||!Number(ev["b"],0,1000000)||!Number(ev["r"],-1000000,1000000)
                    ||ev["e"]!=null&&(ev["e"]!.Type!=JTokenType.Integer||(double)ev["e"]! is not (0 or 1)))return false;
        }
        var rotations=new List<JProperty>();
        foreach(string collection in new[]{"colorNotes","sliders"})
        {
            if(root[collection]==null||root[collection]!.Type==JTokenType.Null)continue;
            if(root[collection] is not JArray items)return false;
            foreach(var item in items)
            {
                if(item is not JObject||NoodleFakeData.IsFake(item,3))continue;
                if(item["customData"] is not JObject data||data.Property("worldRotation") is not JProperty property)continue;
                if(property.Value is not JArray {Count:3} angles
                    ||angles.Any(a=>a.Type is not (JTokenType.Integer or JTokenType.Float)||!float.IsFinite((float)a)||Math.Abs((float)a)>1000000))return false;
                rotations.Add(property);
            }
        }
        if(rotations.Count==0&&!sceneRotation)return false;
        foreach(var rotation in rotations)rotation.Remove();
        return true;
    }
}
