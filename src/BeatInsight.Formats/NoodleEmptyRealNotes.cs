using System;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// A visual-only fake collection cannot supply a real prepared note stream.
internal static class NoodleEmptyRealNotes
{
    static bool Number(JToken? v,double min,double max)=>v!=null&&v.Type is (JTokenType.Integer or JTokenType.Float)
        &&double.IsFinite((double)v)&&(double)v>=min&&(double)v<=max;
    internal static bool Project(JObject root,int major,string characteristic,CancellationToken token)
    {
        if(major!=3||(string?)root["version"]!="3.3.0"||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows" or "Lightshow")
            ||root["customData"] is not JObject metadata||root["_customData"]!=null
            ||root["colorNotes"] is not JArray notes||root["bombNotes"] is not JArray bombs)return false;
        if(new[]{"sliders","burstSliders","_notes","_sliders"}.Any(k=>!NoodleStaticProfile.IsEmptyTrackValue(root[k]))
            ||!NoodleStaticProfile.IsEmptyTrackValue(metadata["fakeBurstSliders"])
            ||!NoodleStaticProfile.IsEmptyTrackValue(metadata["_customEvents"]))return false;
        if(!(metadata["fakeColorNotes"] is JArray {Count:>0}||metadata["fakeBombNotes"] is JArray {Count:>0}))return false;
        foreach(var item in notes.Concat(bombs))
        {
            token.ThrowIfCancellationRequested();
            if(item is not JObject||!NoodleFakeData.IsFake(item,3)||!Number(item["b"],0,1000000)
                ||item["x"]?.Type!=JTokenType.Integer||item["y"]?.Type!=JTokenType.Integer)return false;
        }
        foreach(var note in notes)
            if(note["c"]?.Type!=JTokenType.Integer||(int)note["c"]! is not (0 or 1)
                ||note["d"]?.Type!=JTokenType.Integer||(int)note["d"]! is <0 or >8)return false;
        if(metadata["customEvents"]!=null)
        {
            if(metadata["customEvents"] is not JArray events)return false;
            foreach(var item in events)
            {
                token.ThrowIfCancellationRequested();
                if(item is not JObject ev||ev["t"]?.Type!=JTokenType.String
                    ||(string)ev["t"]! is not ("AnimateTrack" or "AssignPlayerToTrack")
                    ||ev["d"] is not JObject||!Number(ev["b"],0,1000000))return false;
            }
        }
        root["colorNotes"]=new JArray();root["bombNotes"]=new JArray();
        return true;
    }
}
