using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;
using Mono.Cecil;

namespace BeatInsight.Compare;

// Preserve metadata parsing, but replace Euler results for a timing-only experiment.
// This must never be used as physical geometry evidence or production admission.
static class NoodleClockOnlyWallData
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static Quaternion IdentityEuler(float x,float y,float z)=>new(0,0,0,1);
    static Quaternion IdentityEulerVector(Vector3 value)=>new(0,0,0,1);

    internal sealed class Factory
    {
        readonly Type type;
        readonly DynamicMethod constructor;
        readonly ConstructorInfo original;
        public Factory()
        {
            var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
            var custom=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="CustomJSONData");
            type=noodle.GetType("NoodleExtensions.NoodleObstacleData",true)!;
            var baseType=type.BaseType!;
            using(var module=ModuleDefinition.ReadModule(noodle.Location))
            {
                var init=module.Types.Single(t=>t.Name=="NoodleMovementDataProvider").Methods.Single(m=>m.Name=="InitObject");
                var readers=init.Body.Instructions.Select(i=>i.Operand).OfType<MethodReference>()
                    .Where(m=>m.DeclaringType.FullName==baseType.FullName).Select(m=>m.Name).Distinct().Order(StringComparer.Ordinal).ToArray();
                if(!readers.SequenceEqual(new[]{"get_Njs","get_SpawnOffset"})||init.Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.DeclaringType.FullName==baseType.FullName))
                    throw new InvalidDataException("Clock-only rotation adapter requires timing-only InitObject readers");
            }
            original=type.GetConstructors(Flags).Single();
            var identity=typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!;
            var metadataType=custom.GetType("CustomJSONData.CustomBeatmap.CustomData",true)!;
            (OpCode,object?) Euler(OpCode code,object? operand)=>operand is MethodInfo m&&m.DeclaringType==typeof(Quaternion)&&m.Name=="Euler"
                ?(OpCodes.Call,typeof(NoodleClockOnlyWallData).GetMethod(m.GetParameters().Length==1?nameof(IdentityEulerVector):nameof(IdentityEuler),Flags)!):(code,operand);
            var getQuaternion=InstalledTranspilerCompiler.Compile(metadataType.GetMethod("GetQuaternion",Flags)!,identity,Euler).Method;
            var baseConstructor=InstalledTranspilerCompiler.Compile(baseType.GetConstructors(Flags).Single(c=>c.GetParameters().Length==7),identity,(code,operand)=>
                operand is MethodInfo m&&m.DeclaringType==metadataType&&m.Name=="GetQuaternion"?(OpCodes.Call,(object?)getQuaternion):Euler(code,operand),exceptionBlocks:true).Method;
            constructor=InstalledTranspilerCompiler.Compile(original,identity,(code,operand)=>operand is ConstructorInfo c&&c.DeclaringType==baseType
                ?(OpCodes.Call,(object?)baseConstructor):Euler(code,operand),exceptionBlocks:true).Method;
        }
        public object Create(ObstacleData wall,object metadata,float bpm,IDictionary registry)
        {
            var data=RuntimeHelpers.GetUninitializedObject(type);var p=original.GetParameters();
            constructor.Invoke(null,new[]{data,wall,metadata,bpm,Activator.CreateInstance(p[3].ParameterType)!,registry,false,false});return data;
        }
    }
}
