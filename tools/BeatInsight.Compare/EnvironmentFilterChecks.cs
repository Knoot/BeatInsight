using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BeatInsight.Compare;

// Execute the actual predicate; replace only Unity host reads/comparisons.
static class EnvironmentFilterChecks
{
    static string? sceneName;
    static bool present,ring;
    public static bool Equal(UnityEngine.Object? a,UnityEngine.Object? b)=>!present;
    public static bool NotEqual(UnityEngine.Object? a,UnityEngine.Object? b)=>ring;
    public static Scene SceneRead(GameObject? value)=>default;
    public static string? NameRead(ref Scene value)=>sceneName;
    public static UnityEngine.Object? RingRead(GameObject? value)=>null;

    internal static object Run()
    {
        var assembly=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Chroma"));
        var owner=assembly.GetTypes().Single(t=>t.DeclaringType?.Name=="EnvironmentEnhancementManager"&&t.Name=="<>c");
        var method=owner.GetMethods(BindingFlags.Instance|BindingFlags.NonPublic).Single(m=>m.Name.StartsWith("<GetAllGameObjects>b",StringComparison.Ordinal));
        int replacements=0,cases=0,failed=0;
        var compiled=InstalledTranspilerCompiler.Compile(method,typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!,(code,operand)=>
        {
            if(operand is not MethodInfo called)return(code,operand);
            string? target=called.DeclaringType==typeof(UnityEngine.Object)?called.Name switch {"op_Equality"=>nameof(Equal),"op_Inequality"=>nameof(NotEqual),_=>null}:
                called.DeclaringType==typeof(GameObject)?called.Name switch {"get_scene"=>nameof(SceneRead),"GetComponent" when called.IsGenericMethod&&called.GetGenericArguments()[0].Name=="TrackLaneRing"=>nameof(RingRead),_=>null}:
                called.DeclaringType==typeof(Scene)&&called.Name=="get_name"?nameof(NameRead):null;
            if(target==null)return(code,operand);
            replacements++;return(OpCodes.Call,typeof(EnvironmentFilterChecks).GetMethod(target)!);
        }).Method;
        if(replacements!=5)throw new InvalidDataException("Environment predicate host edges changed");
        var results=new List<object>();
        foreach(string? name in new string?[]{null,"","GameCore","StandardGameplay","Environment","NiceEnvironment","MenuEnvironment","EnvironmentMenu","MultiplayerGameplay"})
        foreach(bool exists in new[]{false,true})foreach(bool hasRing in new[]{false,true})
        {
            sceneName=name;present=exists;ring=hasRing;
            bool expected=exists&&name!=null&&(name.Contains("Environment",StringComparison.Ordinal)&&!name.Contains("Menu",StringComparison.Ordinal)||hasRing);
            bool actual=(bool)compiled.Invoke(null,new object?[]{null,null})!;
            cases++;if(actual!=expected)failed++;
            results.Add(new{scene=name,present=exists,ring=hasRing,expected,actual});
        }
        return new{cases,failed,replacements,results,chromaVersion=assembly.GetName().Version?.ToString(),chromaSha256=Comparison.HashFile(assembly.Location),menuAdmissionChanged=false,
            scope="Actual Chroma predicate with controlled Unity scene/component reads and object comparisons; no native scene ownership or descendant traversal execution"};
    }
}
