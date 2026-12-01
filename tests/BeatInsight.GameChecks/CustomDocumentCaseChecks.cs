using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class CustomDocumentCaseChecks
{
    internal static void Run(string manifest)
    {
        int cases=0,checks=0;
        foreach(var row in JArray.Parse(File.ReadAllText(manifest)))
        {
            var request=row.ToObject<MapCase>()!;
            string info=File.ReadAllText(Directory.EnumerateFiles(request.Folder).Single(p=>Path.GetFileName(p).Equals("Info.dat",StringComparison.OrdinalIgnoreCase)));
            var parsed=JObject.Parse(info);
            string json=File.ReadAllText(LocalMap.SafePath(request.Folder,request.File));
            string? audioFile=(string?)(parsed["audio"] as JObject)?["audioDataFilename"];
            string? audio=audioFile==null?null:File.ReadAllText(LocalMap.SafePath(request.Folder,audioFile));
            string level=(string?)row["LevelId"]??"cache-fixture";
            foreach(var timing in new[]{LegacyV2TimingPolicy.NativeDefault,LegacyV2TimingPolicy.CustomSaveData})
            {
                SelectedMapAnalysis Analyze(string path,MapDocuments? documents,AnalysisFeatures features)=>SelectedMapAnalyzer.Load(new SelectedMapRequest(level,request.Characteristic,request.Difficulty,
                    request.Difficulty switch {"Easy"=>0,"Normal"=>1,"Hard"=>2,"Expert"=>3,"ExpertPlus"=>4,_=>throw new InvalidDataException("Unknown difficulty")},path,
                    features:features,documents:documents,timingPolicy:timing));
                var all=new MenuVisibility().Features;
                var baseline=Analyze(LocalMap.SafePath(request.Folder,request.File),null,all);
                var documents=MapDocuments.Custom(info,json,audio,baseline.Duration);
                foreach(var features in new[]{all,AnalysisFeatures.Average,AnalysisFeatures.FirstNotes,AnalysisFeatures.Density,AnalysisFeatures.Squats,AnalysisFeatures.OwnDeaths})
                {
                    var expected=Analyze(LocalMap.SafePath(request.Folder,request.File),null,features);
                    // This path must never be opened: the worker has documents.
                    var actual=Analyze("unreadable/map.dat",documents,features);
                    bool same=JToken.DeepEquals(JToken.FromObject(expected),JToken.FromObject(actual));
                    if(!same)throw new Exception($"Custom documents differ: {request.Characteristic}/{request.Difficulty}, {timing}, {features}");
                    checks++;
                    if((features&AnalysisFeatures.OwnDeaths)!=0)
                    {
                        if(actual.BeatmapSha256!=BeatmapFingerprint.Compute(json))throw new Exception("Captured fingerprint differs");
                        checks++;
                    }
                }
            }
            cases++;
        }
        if(cases==0)throw new InvalidDataException("No custom document cases");
        Console.WriteLine($"Passed {checks} custom document/file parity checks on {cases} real selections; no game process or user history.");
    }
}
