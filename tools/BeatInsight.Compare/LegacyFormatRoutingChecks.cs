using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class LegacyFormatRoutingChecks
{
    static int route;
    static string? forwarded;
    public static IEnumerable Identity(IEnumerable instructions)=>instructions;
    public static BeatmapDataBasicInfo Old(string json){route=2;forwarded=json;return null!;}
    public static BeatmapDataBasicInfo Three(string json){route=3;forwarded=json;return null!;}
    public static BeatmapDataBasicInfo Four(string json){route=4;forwarded=json;return null!;}

    internal static object Run(string gameRoot)
    {
        string source=Path.Combine(gameRoot,"Beat Saber_Data/Managed/DataModels.dll");
        if(Comparison.HashFile(source)!="B95112A1A581F52070195B419600591C98ADFB5E225DCB49C819F69B61C703B8")
            throw new InvalidDataException("Reinspect changed native legacy format routing");
        var assembly=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="DataModels");
        var type=assembly.GetType("BeatmapDataLoader",true)!;
        var original=type.GetMethod("LoadBasicBeatmapData",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,new[]{typeof(string)},null)!;
        int replacements=0;
        var compiled=InstalledTranspilerCompiler.Compile(original,typeof(LegacyFormatRoutingChecks).GetMethod(nameof(Identity))!,(code,operand)=> {
            if(operand is not MethodInfo method||method.Name!="GetBeatmapDataBasicInfoFromSaveDataJson")return(code,operand);
            string target=method.DeclaringType!.Namespace switch {
                "BeatmapDataLoaderVersion2_6_0AndEarlier"=>nameof(Old),"BeatmapDataLoaderVersion3"=>nameof(Three),
                "BeatmapDataLoaderVersion4"=>nameof(Four),_=>throw new InvalidDataException("Native basic format route changed")};
            replacements++;return(OpCodes.Call,typeof(LegacyFormatRoutingChecks).GetMethod(target)!);
        }).Method;
        if(replacements!=3)throw new InvalidDataException("Native format routing endpoints changed");
        var rows=new List<object>();int failed=0;
        foreach(string version in new[]{"1.0.0","1.5.0","1.9.9","2.0.0","2.4.9","2.5.0","2.6.0","3.0.0","3.3.0","4.0.0","5.0.0"})
        {
            string json=new JObject{[new Version(version).Major<3?"_version":"version"]=version}.ToString();
            route=0;forwarded=null;compiled.Invoke(null,new object?[]{null,json});
            int expected=new Version(version).Major<3?2:new Version(version).Major<4?3:4;
            bool pass=route==expected&&forwarded==json;if(!pass)failed++;
            rows.Add(new{version,route,expected,sourcePreserved=forwarded==json,pass});
        }
        return new{cases=rows.Count,failed,replacements,dataModelsSha256=Comparison.HashFile(source),results=rows,
            scope="Actual basic loader route and version helper, with only Unity JSON endpoints replaced by markers. No admission of every old version; gameplay conversion is validated separately."};
    }
}
