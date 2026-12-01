using System.Collections;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class NoodleEmptyNoteChecks
{
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,string inventory)
    {
        var inputs=new List<(string Name,JObject Root,float Bpm,bool Expected,string Characteristic,string Difficulty)>();
        foreach(string variant in new[]{"empty","fake","fake-bomb","override-false","mixed","real-bomb","chain"})
        {
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[],"bombNotes":[],"sliders":[],"burstSliders":[],"customData":{"fakeColorNotes":[],"fakeBombNotes":[],"customEvents":[{"b":0,"t":"AssignPlayerToTrack","d":{"track":"scene"}}]}}""");
            if(variant!="empty")((JArray)root["customData"]!["fakeColorNotes"]!).Add(JObject.Parse("""{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{"track":"scene","animation":{"offsetPosition":[[0,0,0,0],[0,10,0,1]]}}}"""));
            if(variant=="override-false")root["customData"]!["fakeColorNotes"]![0]!["customData"]!["NE_fake"]=false;
            if(variant=="fake-bomb")root["customData"]!["fakeBombNotes"]=JArray.Parse("""[{"b":3,"x":1,"y":0}]""");
            if(variant=="mixed")root["colorNotes"]=JArray.Parse("""[{"b":4,"x":1,"y":0,"c":1,"d":1,"customData":{"uninteractable":true}}]""");
            if(variant=="real-bomb")root["bombNotes"]=JArray.Parse("""[{"b":3,"x":1,"y":0}]""");
            if(variant=="chain")root["burstSliders"]=JArray.Parse("""[{"b":2,"x":0,"y":0,"c":0,"d":1,"tb":3,"tx":1,"ty":0,"sc":4,"s":1}]""");
            inputs.Add((variant,root,120,variant is "empty" or "fake" or "fake-bomb" or "override-false","Standard","Expert"));
        }
        var sources=new List<object>();int real=0;
        foreach(var item in JArray.Parse(File.ReadAllText(inventory)))
        {
            var selected=item.ToObject<BeatInsight.Formats.MapCase>()!;var info=BeatInsight.Formats.LocalMap.Info(selected.Folder);string file=BeatInsight.Formats.LocalMap.SafePath(selected.Folder,selected.File);
            inputs.Add(("real-"+real++,JObject.Parse(File.ReadAllText(file)),(float)(info["_beatsPerMinute"]??info["audio"]!["bpm"])!,true,selected.Characteristic,selected.Difficulty));
            sources.Add(new{selected.Characteristic,selected.Difficulty,selected.File,sourceFileSha256=Comparison.HashFile(file)});
        }
        int failed=0;var results=new List<object>();
        foreach(var input in inputs)
        {
            string source=input.Root.ToString();var native=load(input.Root,input.Bpm);var items=OracleBridge.GetItems(native).ToArray();
            var notes=items.OfType<NoteData>().ToArray();
            bool Fake(NoteData note)=>((IDictionary)note.GetType().GetProperty("customData")!.GetValue(note)!)["NE_fake"] is true;
            int fake=notes.Count(Fake),realNotes=notes.Length-fake,sliders=items.OfType<SliderData>().Count();
            bool zero=realNotes==0&&sliders==0,pass=zero==input.Expected&&input.Root.ToString()==source;
            var docs=BeatInsight.Formats.MapDocuments.Bundled(source,null,input.Bpm,300,input.Characteristic,input.Difficulty);
            var info=JObject.Parse(docs.InfoJson);info["difficultyBeatmaps"]![0]!["customData"]=new JObject{["requirements"]=new JArray("Noodle Extensions")};
            int rank=input.Difficulty switch{"Easy"=>0,"Normal"=>1,"Hard"=>2,"Expert"=>3,"ExpertPlus"=>4,_=>throw new InvalidDataException("Unknown difficulty")};
            var own=BeatInsight.Formats.SelectedMapAnalyzer.Load(new BeatInsight.Formats.SelectedMapRequest("empty-native",input.Characteristic,input.Difficulty,rank,"",features:new BeatInsight.Core.MenuVisibility().Features,
                documents:new BeatInsight.Formats.MapDocuments(info.ToString(),source,file:docs.File)));
            bool ownAvailable=own.NoteError==null;
            bool expectedOwn=input.Expected&&input.Name!="empty";
            pass&=ownAvailable==expectedOwn;
            if(ownAvailable)pass&=own.Corrected.LeftBins.Length==0&&own.Corrected.RightBins.Length==0&&!own.HasLeftNote&&!own.HasRightNote;
            if(!pass)failed++;results.Add(new{input.Name,input.Characteristic,input.Difficulty,input.Expected,notes=notes.Length,fake,realNotes,sliders,zero,ownAvailable,pass});
        }
        return new{cases=inputs.Count,realCases=real,failed,sources,results,
            dependencies=new[]{"CustomJSONData","NoodleExtensions","Heck"}.Select(name=>new{name,sha256=Comparison.HashFile(Path.Combine(gameRoot,"Plugins",name+".dll"))}).ToArray(),
            scope="Actual custom saved-data loader and Noodle fake identity/row processing plus bounded production zero-stream admission. No real note/bomb/slider objects permitted in zero scope. No Unity spawn, collider or physical pose proof."};
    }
}
