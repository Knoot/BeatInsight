using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Nominal note rows only. Unit animation scale is not physical neutrality:
// handedness and Transform/collider consumers retain separate validation.
internal static class NoodleNominalUnitScale
{
    internal static bool Project(JObject root,int major,string characteristic)
    {
        if(major!=2||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows")
            ||root["_notes"] is not JArray notes||!NoodleStaticProfile.IsEmptyTrackValue(root["_sliders"]))return false;
        var scales=new List<JProperty>();
        foreach(var note in notes)
        {
            if(note is not JObject||note["_type"]?.Type!=JTokenType.Integer||(int)note["_type"]! is not (0 or 1)
                ||NoodleFakeData.IsFake(note,2))return false;
            if((note["_customData"] as JObject)?["_animation"] is not JObject animation||animation.Property("_scale") is not JProperty scale)continue;
            if(scale.Value is not JArray {Count:3} values||values.Any(v=>v.Type is not (JTokenType.Integer or JTokenType.Float)||(double)v!=1))return false;
            scales.Add(scale);
        }
        foreach(var scale in scales)
        {
            var animation=(JObject)scale.Parent!;scale.Remove();
            if(animation.Count==0)animation.Parent!.Remove();
        }
        return scales.Count>0;
    }
}
