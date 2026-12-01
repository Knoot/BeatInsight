using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Scale is omitted only from isolated nominal note tracks, never physical data.
internal static class NoodleNominalTrackScale
{
    static bool Number(JToken? v,double min,double max)=>v!=null&&v.Type is (JTokenType.Integer or JTokenType.Float)
        &&double.IsFinite((double)v)&&(double)v>=min&&(double)v<=max;
    static bool Vector(IEnumerable<JToken> values)=>values.All(v=>Number(v,.000001,1000000));
    static bool Scale(JToken value)=>value is JArray a&&(a.Count==3&&Vector(a)
        ||a.Count==2&&a[0] is JArray {Count:4} first&&a[1] is JArray {Count:4} last
        &&Vector(first.Take(3))&&Vector(last.Take(3))&&Number(first[3],0,0)&&Number(last[3],1,1));
    static string? Target(JToken? value)=>value?.Type==JTokenType.String?(string?)value
        :value is JArray {Count:1} one&&one[0].Type==JTokenType.String?(string?)one[0]:null;
    internal static bool Project(JObject root,int major,string characteristic,CancellationToken token)
    {
        if(major!=3||(string?)root["version"]!="3.3.0"||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows")
            ||root["customData"] is not JObject metadata||metadata["customEvents"] is not JArray source
            ||root["colorNotes"] is not JArray notes
            ||!source.Any(e=>e is JObject&&e["t"]?.Type==JTokenType.String&&(string)e["t"]! =="AnimateTrack"
                &&e["d"] is JObject d&&d["scale"]!=null))return false;
        // Scale proposals cannot remove unsupported event kinds. Isolation
        // would reject them after all note/curve work, so reject before that work.
        if(!NoodleIsolatedVisualTracks.HasOnlyKnownEventKinds(source,token))return false;
        try
        {
            var noteNames=new HashSet<string>(StringComparer.Ordinal);
            foreach(var note in notes)
            {
                token.ThrowIfCancellationRequested();
                if(note is not JObject||note["customData"]!=null&&note["customData"]!.Type!=JTokenType.Null&&note["customData"] is not JObject)return false;
                var value=(note["customData"] as JObject)?["track"];if(value==null||NoodleStaticProfile.IsEmptyTrackValue(value))continue;
                NoodleStaticProfile.ValidateTrackAssignmentCancelable(value,true,token);
                noteNames.UnionWith(value is JArray names?names.Select(n=>(string)n!):new[]{(string)value!});
            }
            bool Relevant(JToken ev)=>ev is JObject&&(string?)ev["t"]=="AnimateTrack"&&ev["d"] is JObject d
                &&Target(d["track"]) is string name&&noteNames.Contains(name)&&d["scale"]!=null;
            if(!source.Any(Relevant))return false;
            var proposals=new List<(int Index,string Track)>();
            // Collect validated proposals without altering the source.
            for(int i=source.Count-1;i>=0;i--)
            {
                token.ThrowIfCancellationRequested();if(!Relevant(source[i]))continue;
                var ev=(JObject)source[i];var data=(JObject)ev["d"]!;
                if(ev.Properties().Any(p=>p.Name is not ("b" or "t" or "d"))||!Number(ev["b"],0,1000000)
                    ||data.Properties().Any(p=>p.Name is not ("track" or "scale" or "duration"))
                    ||data["duration"]!=null&&!Number(data["duration"],0,1000000)||!Scale(data["scale"]!))return false;
                proposals.Add((i,Target(data["track"])!));
            }
            token.ThrowIfCancellationRequested();
            var omitted=proposals.Select(p=>p.Index).ToHashSet();
            IEnumerable<JToken> ProjectedEvents()
            {
                for(int i=0;i<source.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    if(!omitted.Contains(i))yield return source[i];
                }
            }
            var isolated=NoodleIsolatedVisualTracks.ReadProjectedCancelable(root,major,true,ProjectedEvents(),token);
            token.ThrowIfCancellationRequested();
            var accepted=proposals.Where(p=>isolated.Contains(p.Track)).ToArray();
            if(accepted.Length==0)return false;
            foreach(var item in accepted.OrderByDescending(p=>p.Index))source.RemoveAt(item.Index);
            return true;
        }
        catch(Exception e) when(e is NotSupportedException or FormatException or OverflowException or InvalidCastException or ArgumentException)
        {return false;}
    }
}
