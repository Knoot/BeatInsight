using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class CustomV2TimingChecks
{
    internal static object Run(OriginalOracle oracle,string gameRoot,string output,string? requests=null)
    {
        GameLoader.Load(gameRoot,"{\"version\":\"3.3.0\",\"colorNotes\":[]}",120,noodleExtensions:true);
        var load=InstalledCustomV2Loader.Create(gameRoot,noodleRows:false);
        string fixtures=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"custom-v2-timing-fixtures");Directory.CreateDirectory(fixtures);
        var inputs=new List<(string Name,JObject Json,float Bpm)>();
        foreach(string version in new[]{"1.5.0","2.0.0","2.2.0","2.4.9","2.5.0","2.6.0"})
        foreach(int type in new[]{10,100})foreach(var values in new[]{(0,180),(180,90),(0,0),(-1,120)})
            inputs.Add(($"v{version}-{type}-{values.Item1}-{values.Item2}",JObject.Parse($$"""{"_version":"{{version}}","_notes":[{"_time":1,"_lineIndex":0,"_lineLayer":0,"_type":0,"_cutDirection":1},{"_time":4,"_lineIndex":3,"_lineLayer":0,"_type":1,"_cutDirection":1}],"_events":[{"_time":2,"_type":{{type}},"_value":{{values.Item1}},"_floatValue":{{values.Item2}}}]}"""),120));
        int real=0;
        if(requests!=null)foreach(var item in JArray.Parse(File.ReadAllText(requests)))
        {
            var selected=item.ToObject<MapCase>()!;var info=LocalMap.Info(selected.Folder);
            inputs.Add(("real-"+real++,JObject.Parse(File.ReadAllText(LocalMap.SafePath(selected.Folder,selected.File))),
                (float)(info["_beatsPerMinute"]??info["audio"]!["bpm"])!));
        }
        var results=new List<object>();int failed=0;
        foreach(var input in inputs)
        {
            string original=input.Json.ToString();
            // Verification copy only: represent the installed custom conversion
            // in already supported fields, independently of production policy.
            var verification=(JObject)input.Json.DeepClone();
            if(new Version((string)verification["_version"]!)<new Version(2,5,0))
            {
                foreach(var ev in (verification["_events"] as JArray)??new JArray())
                    if((int?)ev["_type"]==100&&((int?)ev["_value"]??0)!=0)ev["_floatValue"]=ev["_value"]!.DeepClone();
                verification["_version"]="2.5.0";
            }
            string folder=Path.Combine(fixtures,input.Name);Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,"Info.dat"),new JObject{["version"]="4.0.1",["audio"]=new JObject{["bpm"]=input.Bpm,["songDuration"]=300},
                ["difficultyBeatmaps"]=new JArray(new JObject{["characteristic"]="Standard",["difficulty"]="Expert",["beatmapDataFilename"]="map.dat"})}.ToString());
            File.WriteAllText(Path.Combine(folder,"map.dat"),original);
            bool usable=false,accepted=false;int differences=0;string? error=null;
            try
            {
                var native=load(input.Json,input.Bpm);
                usable=OracleBridge.GetItems(native).OfType<NoteData>().All(n=>float.IsFinite(n.time)&&n.time>=0);
                try
                {
                    var own=LocalMap.LoadDocuments(MapDocuments.Bundled(verification.ToString(),null,input.Bpm,300,"Standard","Expert"),"Standard","Expert");accepted=true;
                    var expected=oracle.Analyze(own.Input,native);var actual=CompatibleAnalysis.Analyze(own.Input,history:OriginalOracle.HistoryFixture(own.Input));
                    differences=Comparison.Diff(expected,actual).Count+Comparison.InputDiff(oracle.LastPrepared.Notes,own.Input.Notes.Where(n=>n.ScoringType<=3).ToArray());
                    expected.HistoryIndices=Array.Empty<int>();expected.HistorySeconds=Array.Empty<float>();expected.HistoryNormalized=Array.Empty<float>();
                    var sourceResult=SelectedMapAnalyzer.Load(new SelectedMapRequest("custom-v2-timing","Standard","Expert",3,Path.Combine(folder,"map.dat"),
                        features:new MenuVisibility().Features,timingPolicy:LegacyV2TimingPolicy.CustomSaveData));
                    if(sourceResult.NoteError!=null||Comparison.Diff(expected,sourceResult.Corrected).Count!=0
                        ||sourceResult.BeatmapSha256!=BeatmapFingerprint.Compute(original)||sourceResult.TimingPolicy!=LegacyV2TimingPolicy.CustomSaveData)differences++;
                }
                catch(NotSupportedException){if(usable)differences++;}
            }
            catch(Exception exception){error=exception.GetBaseException().ToString();differences++;}
            if(!usable)
            {
                try
                {
                    var rejected=SelectedMapAnalyzer.Load(new SelectedMapRequest("custom-v2-timing","Standard","Expert",3,Path.Combine(folder,"map.dat"),
                        features:new MenuVisibility().Features,timingPolicy:LegacyV2TimingPolicy.CustomSaveData));
                    if(rejected.NoteError==null)differences++;
                }
                catch(NotSupportedException){}
            }
            bool pass=differences==0&&usable==accepted&&input.Json.ToString()==original;
            if(!pass)failed++;results.Add(new{input.Name,usable,accepted,differences,error,pass});
        }
        return new{cases=inputs.Count,realCases=real,failed,results,scope="Installed custom v2 deserialize/pre-conversion/converters/factory with original rows and no Noodle row processing, versus an explicit verification copy. Source unchanged; no live patch registration or Unity lifecycle proof."};
    }
}
