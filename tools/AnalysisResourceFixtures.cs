using System.Linq;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Tooling;

// Shared immutable synthetic sources for explicit resource measurements only.
internal static class AnalysisResourceFixtures
{
    internal static SelectedMapRequest Create(int count,string kind)
    {
        var notes=new JArray(Enumerable.Range(0,count).Select(i=>new JObject{["b"]=i*.5,["x"]=i%4,["y"]=i%3,["c"]=i%2,["d"]=1}));
        var root=new JObject{["version"]="3.3.0",["colorNotes"]=notes,["bombNotes"]=new JArray(),["obstacles"]=new JArray(),["sliders"]=new JArray(),["burstSliders"]=new JArray()};
        if(kind!="plain")
        {
            foreach(var note in notes)note["customData"]=new JObject{["track"]="shared"};
            var events=new JArray(Enumerable.Range(0,count/10).Select(i=>new JObject{["b"]=i*4,["t"]="AnimateTrack",["d"]=new JObject{["track"]="shared",["duration"]=1,["scale"]=new JArray(.5,1,1)}}));
            if(kind=="shared-rotation")foreach(var ev in events)
            {
                var data=(JObject)ev["d"]!;data.Remove("scale");
                data["localRotation"]=new JArray(Enumerable.Range(0,128).Select(k=>new JArray(0,45*k/127d,0,k/127d)));
            }
            if(kind=="shared-player")events.Insert(0,new JObject{["b"]=0,["t"]="AssignPlayerToTrack",["d"]=new JObject{["track"]="shared"}});
            var definitions=new JObject();for(int i=0;i<32;i++)definitions[$"curve-{i}"]=new JArray(Enumerable.Range(0,128).Select(k=>new JArray(0,k/127d,0,k/127d)));
            root["customData"]=new JObject{["customEvents"]=events,["pointDefinitions"]=definitions};
        }
        var documents=MapDocuments.Bundled(root.ToString(Newtonsoft.Json.Formatting.None),null,120,count*.25f+1,"Standard","Expert");
        var info=JObject.Parse(documents.InfoJson);
        if(kind!="plain")info["difficultyBeatmaps"]![0]!["customData"]=new JObject{["requirements"]=new JArray("Noodle Extensions")};
        return new SelectedMapRequest("resource-measurement","Standard","Expert",3,"",features:new MenuVisibility().Features,
            documents:new MapDocuments(info.ToString(),documents.BeatmapJson));
    }
}
