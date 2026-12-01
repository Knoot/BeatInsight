using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

if(args.Length is not (1 or 2))throw new ArgumentException("Supply the installed game directory and optional custom document case manifest.");
string game=Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving+=(_,name)=>
{
    string path=Path.Combine(game,"Beat Saber_Data","Managed",name.Name+".dll");
    return File.Exists(path)?AssemblyLoadContext.Default.LoadFromAssemblyPath(path):null;
};
Run(game);
if(args.Length==2)CustomDocumentCaseChecks.Run(args[1]);

[MethodImpl(MethodImplOptions.NoInlining)]
static void Run(string game)
{
    bool modern=File.ReadAllText(Path.Combine(game,"BeatSaberVersion.txt")).Trim().Split('_')[0]=="1.44.1";
    if((LocalMap.GameVersion=="1.44.1")!=modern)throw new Exception("Formats policy differs from the selected game.");
    int checks=0;
    void Check(bool value,string name){if(!value)throw new Exception(name);checks++;}
    NoteData Note()=>NoteData.CreateBasicNoteData(1,2,0,1,(NoteLineLayer)0,(ColorType)0,(NoteCutDirection)1);
    {
        var model=(BeatmapLevelsModel)RuntimeHelpers.GetUninitializedObject(typeof(BeatmapLevelsModel));
        var loader=(CustomLevelLoader)RuntimeHelpers.GetUninitializedObject(typeof(CustomLevelLoader));
        var cache=new Dictionary<string,CustomLevelLoader.LoadedSaveData>();
        const string cachedInfo="{\"_version\":\"2.1.0\",\"_customData\":{\"requirements\":[\"Noodle Extensions\"]}}";
        cache["level"]=new CustomLevelLoader.LoadedSaveData{customLevelFolderInfo=new CustomLevelFolderInfo("unused-folder","unused",cachedInfo)};
        typeof(BeatmapLevelsModel).GetField("_customLevelLoader",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(model,loader);
        typeof(CustomLevelLoader).GetField("_loadedBeatmapSaveData",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(loader,cache);
        Check(ReferenceEquals(BeatInsight.Mod.CachedCustomInfo.Read(model,"level"),cachedInfo),"Installed cache returns original Info text without serialization or files");
        bool missing=false;try{BeatInsight.Mod.CachedCustomInfo.Read(model,"missing");}catch(NotSupportedException){missing=true;}
        Check(missing,"Missing cached Info cannot fall back to disk");
        cache["empty"]=new CustomLevelLoader.LoadedSaveData{customLevelFolderInfo=new CustomLevelFolderInfo("unused-folder","unused"," ")};
        bool empty=false;try{BeatInsight.Mod.CachedCustomInfo.Read(model,"empty");}catch(InvalidDataException){empty=true;}
        Check(empty,"Empty cached Info is rejected explicitly");
    }
    foreach(string sequence in Sequences("",4))
    {
        var note=Note();bool head=false,tail=false,chain=false;int expected=1;
        foreach(char action in sequence)
        {
            string method=action switch {'H'=>"MarkAsSliderHead",'T'=>"MarkAsSliderTail",_=>"ChangeToBurstSliderHead"};
            typeof(NoteData).GetMethod(method,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(note,null);
            if(action=='H'){head=true;expected=modern&&chain?(tail?10:9):(tail?6:2);}
            else if(action=='T'){tail=true;expected=chain?(modern&&head?10:7):(head?6:3);}
            else {chain=true;expected=modern&&head?(tail?10:9):(tail?7:4);}
            Check((int)note.scoringType==expected,"Installed role transitions: "+sequence+" / "+action);
        }
    }
    const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat"}]}""";
    foreach(bool arcHead in new[]{false,true})foreach(bool arcTail in new[]{false,true})foreach(bool chain in new[]{false,true})
    {
        var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":1,"y":0,"c":0,"d":1}]}""");
        var arcs=new JArray();
        if(arcTail)arcs.Add(JObject.Parse("""{"b":0,"x":0,"y":0,"c":0,"d":1,"tb":2,"tx":1,"ty":0,"tc":1}"""));
        else if(arcHead)arcs.Add(JObject.Parse("""{"b":0,"x":0,"y":0,"c":0,"d":1,"tb":2,"tx":0,"ty":0,"tc":1}"""));
        if(arcHead)arcs.Add(JObject.Parse("""{"b":2,"x":1,"y":0,"c":0,"d":1,"tb":6,"tx":2,"ty":0,"tc":1}"""));
        root["sliders"]=arcs;
        if(chain)root["burstSliders"]=JArray.Parse("""[{"b":2,"x":1,"y":0,"c":0,"d":1,"tb":4,"tx":2,"ty":0,"sc":4,"s":1}]""");
        var map=LocalMap.LoadDocuments(new MapDocuments(info,root.ToString(),file:"map.dat"),"Standard","Expert",AnalysisFeatures.Average|AnalysisFeatures.Density,includeSwingWindowWalls:false);
        int expectedCount=chain&&arcHead&&!arcTail&&!modern?2:1;
        Check(map.Input.Notes.Length==expectedCount,"Prepared physical head count: "+(arcHead,arcTail,chain));
        Check(map.Input.Notes.Count(n=>n.SliceCount==4)==(chain?1:0),"One prepared chain per head");
        Check(CompatibleAnalysis.Analyze(map.Input,reproduceKnownDefects:false).LeftBins.Sum()==1,"Overlapping arc/chain head is one swing");
    }
    Console.WriteLine($"Passed {checks} installed-game role/preparation checks; profile {LocalMap.AnalysisProfileVersion}; no Unity process.");
}

static IEnumerable<string> Sequences(string prefix,int remaining)
{
    if(prefix.Length>0)yield return prefix;
    if(remaining==0)yield break;
    foreach(char action in "HTC")foreach(string sequence in Sequences(prefix+action,remaining-1))yield return sequence;
}
