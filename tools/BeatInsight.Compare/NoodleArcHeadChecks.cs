using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Mono.Cecil;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class NoodleArcHeadChecks
{
    internal static object Run(string gameRoot)
    {
        string hash=Comparison.HashFile(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"));
        if(hash is not ("FE50124E33631EED7ECB78EA1A19BB7EA64CC12974B0298DAD991672C2ABDA95" or "27AEA38F44F70D3E0EC4A1893E958BCC2FE3F5E4C6247FE780B331CB4C1F8B89"))throw new InvalidDataException("Arc head consumer changed");
        GameLoader.Load(gameRoot,"""{"version":"3.3.0","colorNotes":[]}""",120,noodleExtensions:true);
        if(Comparison.HashFile(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"))!="A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E")throw new InvalidDataException("Arc head target assembly changed");
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var custom=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="CustomJSONData");
        var heck=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Plugins/Heck.dll"));
        var main=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"));
        var metadataType=custom.GetType("CustomJSONData.CustomBeatmap.CustomData",true)!;
        var patchType=noodle.GetType("NoodleExtensions.HarmonyPatches.Objects.SliderInitNoodlifier",true)!;
        var compare=patchType.GetMethod("CompareCustomData",flags)!;var speed=patchType.GetMethod("GetCustomNjs",flags)!;
        var target=compare.GetCustomAttributesData().Single(a=>a.AttributeType.FullName=="SiraUtil.Affinity.AffinityPatchAttribute");
        if(target.ConstructorArguments[0].Value is not Type targetType||targetType.Name!="SliderController"
            ||(string?)target.ConstructorArguments[1].Value!="IsNoteStartOfThisSlider")throw new InvalidDataException("Arc head patch target changed");
        if(!compare.GetParameters().Select(p=>p.Name).SequenceEqual(new[]{"____sliderData","noteData","__result"}))throw new InvalidDataException("Arc head field injection changed");
        var controller=RuntimeHelpers.GetUninitializedObject(targetType);
        var sliderField=targetType.GetField("_sliderData",flags)!;
        var originalHead=targetType.GetMethod("IsNoteStartOfThisSlider",flags)!;
        using var module=ModuleDefinition.ReadModule(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"));
        IEnumerable<TypeDefinition> All(IEnumerable<TypeDefinition> types)=>types.SelectMany(t=>new[]{t}.Concat(All(t.NestedTypes)));
        var references=All(module.Types).SelectMany(t=>t.Methods).Where(m=>m.HasBody).SelectMany(m=>m.Body.Instructions.Select(i=>(Method:m,Instruction:i)))
            .Where(p=>p.Instruction.Operand is FieldReference f&&f.DeclaringType.Name=="SliderInitNoodlifier"&&f.Name=="_getNjs").ToArray();
        if(references.Length!=2||!references.Any(p=>p.Method.IsConstructor&&p.Instruction.OpCode.Code==Mono.Cecil.Cil.Code.Stfld)
            ||!references.Any(p=>p.Method.Name=="Dispose"&&p.Instruction.OpCode.Code==Mono.Cecil.Cil.Code.Ldfld)
            ||speed.GetCustomAttributesData().Any(a=>a.AttributeType.Namespace=="SiraUtil.Affinity"))throw new InvalidDataException("Arc custom NJS hook wiring changed");
        var owner=RuntimeHelpers.GetUninitializedObject(patchType);
        var movementType=main.GetType("BeatmapObjectSpawnMovementData",true)!;
        var movement=RuntimeHelpers.GetUninitializedObject(movementType);
        movementType.GetField("_noteLinesCount",flags)!.SetValue(movement,4);
        patchType.GetField("_movementData",flags)!.SetValue(owner,movement);
        var contextCtor=heck.GetType("Heck.Deserialize.DeserializedData",true)!.GetConstructors(flags).Single();
        object? Convert(JToken value)=>value is JArray a?a.Select(Convert).ToList():value.Type==JTokenType.Null?null:(object)(float)value;
        IDictionary Metadata(JArray? position,int major,float? njs=null)
        {
            var data=(IDictionary)Activator.CreateInstance(metadataType)!;
            if(position!=null)data[major==2?"_position":"coordinates"]=Convert(position);
            if(njs.HasValue)data[major==2?"_noteJumpMovementSpeed":"noteJumpMovementSpeed"]=njs.Value;
            return data;
        }
        object Parse(string kind,object item,IDictionary metadata,int major)
        {
            var ctor=noodle.GetType("NoodleExtensions.Noodle"+kind+"Data",true)!.GetConstructors(flags).Single();var p=ctor.GetParameters();
            return ctor.Invoke(new object[]{item,metadata,120f,Activator.CreateInstance(p[3].ParameterType)!,Activator.CreateInstance(p[4].ParameterType)!,major==2,false});
        }
        void Bind(object slider,object parsedSlider,object note,object parsedNote,int bindings)
        {
            var args=contextCtor.GetParameters().Select(p=>Activator.CreateInstance(p.ParameterType)!).ToArray();
            var objects=(IDictionary)args[2];if((bindings&1)!=0)objects[slider]=parsedSlider;if((bindings&2)!=0)objects[note]=parsedNote;
            patchType.GetField("_deserializedData",flags)!.SetValue(owner,contextCtor.Invoke(args));
        }
        int cases=0,failed=0,speedCases=0,originalFallbackCalls=0;var results=new List<object>();
        foreach(int major in new[]{2,3})foreach(int bindings in Enumerable.Range(0,4))
        foreach(bool sameTime in new[]{false,true})foreach(bool sameColor in new[]{false,true})foreach(int geometry in Enumerable.Range(0,8))
        {
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":1,"y":1,"c":0,"d":1}],"sliders":[{"b":2,"x":1,"y":1,"c":0,"d":1,"tb":4,"tx":1,"ty":1,"tc":1}]}""");
            if(!sameTime)root["colorNotes"]![0]!["b"]=2.02f;
            if(!sameColor)root["colorNotes"]![0]!["c"]=1;
            if(geometry==7)root["sliders"]![0]!["x"]=0;
            var map=GameLoader.Load(gameRoot,root.ToString(),120);var items=OracleBridge.GetItems(map).ToArray();
            var slider=items.OfType<SliderData>().Single();var note=items.OfType<NoteData>().Single();
            JArray? sp=null,np=null;
            if(geometry is 1 or 2 or 3){sp=new JArray(-1.5f,.25f);np=new JArray(geometry==2?-1.25f:-1.5f,geometry==3?.5f:.25f);}
            if(geometry==4)sp=new JArray(-1,1);
            if(geometry==5)np=new JArray(-1,1);
            if(geometry==6){sp=new JArray(JValue.CreateNull(),1);np=new JArray(-1,JValue.CreateNull());}
            Bind(slider,Parse("Slider",slider,Metadata(sp,major),major),note,Parse("Note",note,Metadata(np,major),major),bindings);
            object?[] args={slider,note,false};bool fallback=(bool)compare.Invoke(owner,args)!;bool match=(bool)args[2]!;
            bool eligible=sameTime&&sameColor,expectedFallback=eligible&&bindings!=3;
            bool expectedMatch=eligible&&bindings==3&&geometry is not (2 or 3 or 7);
            sliderField.SetValue(controller,slider);
            bool final=match;
            if(fallback){originalFallbackCalls++;final=(bool)originalHead.Invoke(controller,new object[]{note})!;}
            bool expectedFinal=eligible&&(bindings==3?geometry is not (2 or 3 or 7):geometry!=7);
            bool pass=fallback==expectedFallback&&match==expectedMatch&&final==expectedFinal;cases++;if(!pass)failed++;
            results.Add(new{major,bindings,sameTime,sameColor,geometry,fallback,match,final,expectedFallback,expectedMatch,expectedFinal,pass});
        }
        foreach(int major in new[]{2,3})foreach(int bindings in Enumerable.Range(0,4))foreach(float? njs in new float?[]{null,12,20})foreach(float original in new[]{10f,16f})
        {
            var map=GameLoader.Load(gameRoot,"""{"version":"3.3.0","colorNotes":[{"b":2,"c":0,"d":1}],"sliders":[{"b":2,"c":0,"d":1,"tb":4,"tc":1}]}""",120);
            var items=OracleBridge.GetItems(map).ToArray();var slider=items.OfType<SliderData>().Single();var note=items.OfType<NoteData>().Single();
            Bind(slider,Parse("Slider",slider,Metadata(null,major,njs),major),note,Parse("Note",note,Metadata(null,major,99),major),bindings);
            float actual=(float)speed.Invoke(owner,new object[]{original,slider})!,expected=(bindings&1)!=0?njs??original:original;
            bool pass=actual==expected;speedCases++;if(!pass)failed++;results.Add(new{major,bindings,njs,original,actual,expected,pass});
        }
        return new{cases,speedCases,originalFallbackCalls,failed,results,extensionSha256=hash,headTarget="SliderController.IsNoteStartOfThisSlider",
            njsDelegateUses=references.Select(p=>new{method=p.Method.FullName,opcode=p.Instruction.OpCode.Code.ToString()}).ToArray(),njsMethodIsAffinityHook=false,menuAdmissionChanged=false,
            scope="Actual CompareCustomData prefix and manually composed original head fallback with real metadata/context and checked field-injection names. GetCustomNjs exercised directly: its known delegate field has constructor/disposal uses only and no Affinity hook. Explicit four-lane v2/v3 inputs; Affinity wrapper generation, handedness, tail association, geometry trajectory and Unity lifecycle not executed."};
    }
}
