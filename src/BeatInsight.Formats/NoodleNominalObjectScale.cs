using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Verified positive inline scale supplies nominal rows, never physical pose.
internal static class NoodleNominalObjectScale
{
    static bool Number(JToken v,double min,double max)=>v.Type is (JTokenType.Integer or JTokenType.Float)
        &&double.IsFinite((double)v)&&(double)v>=min&&(double)v<=max;
    static bool Vector(IEnumerable<JToken> values)=>values.All(v=>Number(v,.000001,1000000));
    internal static bool Project(JObject root,int major,string characteristic,CancellationToken token)
    {
        if(major!=3||(string?)root["version"]!="3.3.0"||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows")
            ||root["colorNotes"] is not JArray notes||!NoodleStaticProfile.IsEmptyTrackValue(root["bombNotes"])
            ||!NoodleStaticProfile.IsEmptyTrackValue(root["burstSliders"])
            ||!notes.Any(n=>n is JObject&&(n["customData"] as JObject)?["animation"] is JObject a&&a["scale"]!=null))return false;
        var remove=new List<JProperty>();
        foreach(var note in notes)
        {
            token.ThrowIfCancellationRequested();
            if(note is not JObject||NoodleFakeData.IsFake(note,3)||note["c"]?.Type!=JTokenType.Integer||(int)note["c"]! is not (0 or 1))return false;
            if(note["customData"]!=null&&note["customData"]!.Type!=JTokenType.Null&&note["customData"] is not JObject)return false;
            if((note["customData"] as JObject)?["animation"] is not JObject animation||animation.Property("scale") is not {} scale)continue;
            if(animation.Count!=1||scale.Value is not JArray points)return false;
            bool accepted=points.Count==3&&Vector(points);
            if(points.Count is 1 or 2&&points[0] is JArray {Count:4} first&&Vector(first.Take(3))&&Number(first[3],0,0))
                accepted=points.Count==1||points[1] is JArray {Count:4} last&&Vector(last.Take(3))&&Number(last[3],.000001,1);
            if(!accepted)return false;
            remove.Add(scale);
        }
        foreach(var scale in remove)
        {var animation=(JObject)scale.Parent!;scale.Remove();animation.Parent!.Remove();}
        return remove.Count>0;
    }
}
