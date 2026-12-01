using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Track orientation is omitted only from the nominal note stream. This supplies
// no physical tilt and never projects a track shared with scene/wall/parent data.
internal static class NoodleNominalTrackRotation
{
    internal static JArray CloneEvents(IEnumerable<JToken> source,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result=new JArray();
        foreach(var entry in source)
        {
            token.ThrowIfCancellationRequested();
            result.Add(CloneEventToken(entry,token));
            token.ThrowIfCancellationRequested();
        }
        token.ThrowIfCancellationRequested();
        return result;
    }
    static JToken CloneEventToken(JToken value,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Container traversal must not hide a whole large curve from cancellation.
        JToken copy;
        switch(value.Type)
        {
            case JTokenType.Object:
                var obj=new JObject();
                for(var child=value.First;child!=null;child=child.Next)obj.Add(CloneEventToken(child,token));
                copy=obj;break;
            case JTokenType.Array:
                var array=new JArray();
                for(var child=value.First;child!=null;child=child.Next)array.Add(CloneEventToken(child,token));
                copy=array;break;
            case JTokenType.Constructor:
                var constructor=new JConstructor(((JConstructor)value).Name!);
                for(var child=value.First;child!=null;child=child.Next)constructor.Add(CloneEventToken(child,token));
                copy=constructor;break;
            case JTokenType.Property:
                var property=(JProperty)value;
                copy=new JProperty(property.Name,CloneEventToken(property.Value,token));break;
            default:
                copy=value.DeepClone();break;
        }
        if(value is JContainer&&value.Annotation<object>()!=null)foreach(var annotation in value.Annotations<object>())
        {token.ThrowIfCancellationRequested();copy.AddAnnotation(annotation);}
        token.ThrowIfCancellationRequested();
        return copy;
    }
    static bool Number(JToken value)=>value.Type is (JTokenType.Integer or JTokenType.Float)
        &&double.IsFinite((double)value)&&(double)value>=0&&(double)value<=1000000;
    internal static bool Project(JObject root,int major,string characteristic,out HashSet<string> affected)
        =>ProjectCancelable(root,major,characteristic,out affected,default);
    internal static bool ProjectCancelable(JObject root,int major,string characteristic,out HashSet<string> affected,CancellationToken token)
    {
        affected=new HashSet<string>(StringComparer.Ordinal);
        token.ThrowIfCancellationRequested();
        if(major!=3||characteristic is not ("Standard" or "Lawless" or "OneSaber" or "NoArrows")
            ||root["customData"] is not JObject metadata||metadata["customEvents"] is not JArray source
            ||!source.Any(e=>e is JObject item&&item["t"]?.Type==JTokenType.String&&(string)item["t"]! =="AnimateTrack"
                &&item["d"] is JObject data&&data["localRotation"]!=null))return false;
        if(!NoodleIsolatedVisualTracks.HasOnlyKnownEventKinds(source,token))return false;
        // Only events are edited for isolation; notes, definitions and scene
        // data can be inspected directly through the read-only projection.
        var events=CloneEvents(source,token);
        token.ThrowIfCancellationRequested();
        var projections=new List<(int Index,string[] Targets,bool Rotation,bool Offset,bool RemoveEvent)>();
        try
        {
            for(int i=events.Count-1;i>=0;i--)
            {
                token.ThrowIfCancellationRequested();
                if(events[i] is not JObject ev||ev["d"] is not JObject data||ev["t"]?.Type!=JTokenType.String)continue;
                string type=(string)ev["t"]!;
                if(type is not ("AnimateTrack" or "AssignPathAnimation"))continue;
                if(ev.Properties().Any(p=>p.Name is not ("b" or "t" or "d"))||ev["b"]==null||!Number(ev["b"]!))return false;
                // Both verified providers reject exactly empty data before
                // binding any module handler; native dispatch returns at Resolve.
                if(data.Count==0){projections.Add((i,Array.Empty<string>(),false,false,true));events.RemoveAt(i);continue;}
                var target=data["track"];if(target==null||NoodleStaticProfile.IsEmptyTrackValue(target))return false;
                NoodleStaticProfile.ValidateTrackAssignmentCancelable(target,true,token);
                if(data["duration"]!=null&&!Number(data["duration"]!))return false;
                if(data["repeat"]!=null&&(data["repeat"]!.Type!=JTokenType.Integer||!Number(data["repeat"]!)||type!="AnimateTrack"))return false;
                if(data["easing"]!=null&&(data["easing"]!.Type!=JTokenType.String||!NoodleVectorEasing.TryRead((string)data["easing"]!,out _)))return false;
                bool rotation=false,changed=false,removeOffset=false;
                if(type=="AnimateTrack"&&data["localRotation"] is JToken angles&&NoodleVectorCurve.TryReadCancelable(angles,out _,token))
                {data.Remove("localRotation");rotation=true;changed=true;}
                if(data["offsetPosition"] is JToken offset&&NoodleVectorCurve.TryReadCancelable(offset,out var curve,token)&&curve!.AlwaysZero)
                {data.Remove("offsetPosition");changed=true;removeOffset=true;}
                if(!changed)continue;
                string[] names=target is JArray array?array.Select(n=>(string)n!).ToArray():new[]{(string)target!};
                bool removeEvent=data.Properties().All(p=>p.Name is "track" or "duration" or "repeat" or "easing");
                projections.Add((i,names,rotation,removeOffset,removeEvent));
                if(removeEvent)events.RemoveAt(i);
            }
            var candidates=NoodleIsolatedVisualTracks.ReadProjectedCancelable(root,major,true,events,token);
            token.ThrowIfCancellationRequested();
            var accepted=projections.Where(p=>p.Targets.All(candidates.Contains)).ToArray();
            foreach(var p in accepted.Where(p=>p.Rotation))affected.UnionWith(p.Targets);
            if(affected.Count==0)return false;
            token.ThrowIfCancellationRequested();
            // Proposals already follow descending source indices. Commit only
            // validated edits; do not parse curves again after mutation starts.
            foreach(var p in accepted)
            {
                var data=(JObject)source[p.Index]!["d"]!;
                if(p.Rotation)data.Remove("localRotation");
                if(p.Offset)data.Remove("offsetPosition");
                if(p.RemoveEvent)source.RemoveAt(p.Index);
            }
            return true;
        }
        catch(Exception e) when(e is NotSupportedException or FormatException or OverflowException or InvalidCastException or ArgumentException)
        {affected.Clear();return false;}
    }
}
