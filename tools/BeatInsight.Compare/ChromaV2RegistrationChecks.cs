using System.Reflection;
using System.Runtime.Loader;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

// Deserializer activation and source-filter counterfactuals, not scene admission.
static class ChromaV2RegistrationChecks
{
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,string inventory)
    {
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Zenject.dll"));
        var inputs=new List<(string Name,JObject Root,float Bpm,bool Real,int Missing)>();var sources=new List<object>();
        foreach(string version in new[]{"2.2.0","2.6.0"})
        {
            var root=JObject.Parse("""{"_version":"2.6.0","_notes":[{"_time":2,"_lineIndex":0,"_lineLayer":0,"_type":0,"_cutDirection":1,"_customData":{"_track":"notes"}}],"_obstacles":[],"_events":[],"_customData":{"_environment":[{"_id":"fixture","_lookupMethod":"Exact","_track":"scene"}],"_customEvents":[{"_time":0,"_type":"AssignFogTrack","_data":{"_track":"fog"}},{"_time":1,"_type":"AnimateTrack","_data":{"_track":"scene","_position":[0,0,0]}},{"_time":1,"_type":"AnimateTrack","_data":{"_track":"fog","_position":[0,0,0]}}]}}""");
            root["_version"]=version;inputs.Add(("control-"+version,root,120,false,2));
        }
        foreach(var entry in JArray.Parse(File.ReadAllText(inventory)))
        {
            var request=entry.ToObject<MapCase>()!;var info=LocalMap.Info(request.Folder);string path=LocalMap.SafePath(request.Folder,request.File);
            if(Comparison.HashFile(path)!="26E011C028BDAAC86E301958518A3478732DB55BBBF5F847FEF5C9750A14EDD3")
                throw new InvalidDataException("Registration error inventory requires the captured influx Hard source; review changed input before updating expectations");
            string name="real-"+inputs.Count+"-"+request.Difficulty;
            inputs.Add((name,JObject.Parse(File.ReadAllText(path)),(float)info["_beatsPerMinute"]!,true,98));
            sources.Add(new{name,request.Characteristic,request.Difficulty,request.File,mapSha256=Comparison.HashFile(path),infoSha256=Comparison.Hash(info.ToString())});
        }
        int cases=0,failed=0;var results=new List<object>();
        foreach(var input in inputs)
        {
            string before=input.Root.ToString();
            if((string?)input.Root["_version"] is not ("2.2.0" or "2.6.0"))throw new InvalidDataException("Expected pinned v2 registration source");
            var shell=(JObject)input.Root.DeepClone();
            foreach(string collection in new[]{"_notes","_obstacles","_sliders"})foreach(var item in shell[collection]??new JArray())
                if(item["_customData"] is JObject data)foreach(var p in data.Properties().Where(p=>p.Name is not ("_track" or "_fake")).ToArray())p.Remove();
            shell["_events"]=new JArray();
            var events=(JArray)shell["_customData"]!["_customEvents"]!;
            foreach(var ev in events.ToArray())
            {
                if((string?)ev["_type"] is not ("AnimateTrack" or "AssignPlayerToTrack" or "AssignTrackParent" or "AssignFogTrack")){ev.Remove();continue;}
                if(ev["_data"] is JObject data)foreach(var p in data.Properties().Where(p=>p.Name is not ("_track" or "_parentTrack" or "_childrenTracks" or "_worldPositionStays")).ToArray())p.Remove();
            }
            foreach(string mode in new[]{"enabled","disabled","filtered"})
            {
                var working=(JObject)shell.DeepClone();
                if(mode=="filtered")
                {
                    ((JObject)working["_customData"]!).Remove("_environment");((JObject)working["_customData"]!).Remove("_materials");
                    foreach(var ev in ((JArray)working["_customData"]!["_customEvents"]!).Where(e=>(string?)e["_type"]=="AssignFogTrack").ToArray())ev.Remove();
                }
                string workingBefore=working.ToString();var native=load(working,input.Bpm);
                var report=JObject.FromObject(HeckMapChecks.Run(gameRoot,native,input.Bpm,chromaEnabled:mode!="disabled"));
                var errors=(JArray)report["errors"]!;
                var names=errors.Where(e=>e.Type==JTokenType.String&&((string)e!).StartsWith("Could not find track [",StringComparison.Ordinal))
                    .Select(e=>((string)e!).Substring("Could not find track [".Length).TrimEnd('.',']')).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                int expected=mode=="enabled"?0:input.Missing;
                bool pass=(int)report["structuralFailed"]! ==0&&errors.Count==expected&&(int)report["failed"]! ==expected
                    &&errors.All(e=>e.Type==JTokenType.String&&((string)e!).StartsWith("Could not find track [",StringComparison.Ordinal))
                    &&names.Length==(mode=="enabled"?0:input.Real?17:2)&&workingBefore==working.ToString()&&before==input.Root.ToString();
                cases++;if(!pass)failed++;
                results.Add(new{input.Name,input.Real,mode,version=(string)input.Root["_version"]!,nativeVersion=native.GetType().GetProperty("version")!.GetValue(native)!.ToString(),expectedMissingMessages=expected,
                    missingMessages=errors.Count,missingNames=names,pass,binding=report});
            }
        }
        return new{cases,failed,realCases=inputs.Count(i=>i.Real),sources,results,gameStarted=false,menuAdmissionChanged=false,
            scope="Installed v2 loader and full native manager on binding-only copies: all deserializers enabled versus Chroma registration disabled versus Chroma environment/material/fog declarations removed; source version and original documents preserved, geometry/other event properties omitted; captures necessary ambiguity, not live module state, actual filtering, Unity scene construction or physical correctness"};
    }
}
