using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Positive constant v2 scale supplies a nominal stream, never physical pose.
internal static class NoodleNominalConstantScale
{
    internal static bool Project(JObject root,int major,string characteristic,CancellationToken token)
    {
        if(major!=2||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows")
            ||root["_notes"] is not JArray notes||!NoodleStaticProfile.IsEmptyTrackValue(root["_sliders"]))return false;
        var scales=new List<JProperty>();
        foreach(var note in notes)
        {
            token.ThrowIfCancellationRequested();
            if(note is not JObject||note["_type"]?.Type!=JTokenType.Integer||(int)note["_type"]! is not (0 or 1)||NoodleFakeData.IsFake(note,2))return false;
            if((note["_customData"] as JObject)?["_animation"] is not JObject animation||animation.Property("_scale") is not JProperty scale)continue;
            if(scale.Value is not JArray values)return false;
            if(values.Count==1&&values[0] is JArray {Count:4} frame&&frame[3].Type is (JTokenType.Integer or JTokenType.Float)&&(double)frame[3]==0)
                values=new JArray(frame.Take(3));
            if(values.Count!=3||values.Any(v=>v.Type is not (JTokenType.Integer or JTokenType.Float)
                ||!double.IsFinite((double)v)||(double)v<.000001||(double)v>1000000))return false;
            scales.Add(scale);
        }
        foreach(var scale in scales)
        {
            var animation=(JObject)scale.Parent!;scale.Remove();if(animation.Count==0)animation.Parent!.Remove();
        }
        return scales.Count>0;
    }
}
