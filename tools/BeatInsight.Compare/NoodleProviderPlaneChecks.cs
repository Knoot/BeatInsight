using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using UnityEngine;

namespace BeatInsight.Compare;

static class NoodleProviderPlaneChecks
{
    const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    internal static int Check(object provider,float expectedY=0)
    {
        foreach(string name in new[]{"moveStartPosition","moveEndPosition","jumpEndPosition"})
        {
            var v=(Vector3)provider.GetType().GetProperty(name,flags)!.GetValue(provider)!;
            if(v.y!=expectedY||!float.IsFinite(v.x)||!float.IsFinite(v.z))throw new InvalidDataException("Native provider plane mismatch: "+name);
        }
        return 3;
    }
    internal static int HeadControls(object provider)
    {
        var player=provider.GetType().GetField("_playerTransforms",flags)!.GetValue(provider)!;
        var type=player.GetType();var update=type.GetMethod("OverrideHeadPos",flags)!;
        var fields=new[]{"_headWorldPos","_headPseudoLocalPos","_headPseudoLocalZOnlyPos","_overrideHeadPos"}.Select(n=>type.GetField(n,flags)!).ToArray();
        var saved=fields.Select(f=>f.GetValue(player)).ToArray();int checks=0;
        try
        {
            foreach(float z in new[]{-2f,0f,3f})
            {
                update.Invoke(player,new object[]{new Vector3(17,99,z)});
                var head=(Vector3)type.GetProperty("headPseudoLocalZOnlyPos",flags)!.GetValue(player)!;
                if(head.x!=0||head.y!=0||head.z!=z)throw new InvalidDataException("Native head Z projection changed");
                checks+=Check(provider);
            }
        }
        finally{for(int i=0;i<fields.Length;i++)fields[i].SetValue(player,saved[i]);}
        return checks;
    }
    internal static object Audit(string gameRoot)
    {
        string file=Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll");
        if(Comparison.HashFile(file)!="A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E")throw new InvalidDataException("Provider plane assembly changed");
        using var main=ModuleDefinition.ReadModule(file);
        var movement=main.Types.Single(t=>t.Name=="BeatmapObjectSpawnMovementData");
        var centers=movement.Methods.Where(m=>m.HasBody).SelectMany(m=>m.Body.Instructions).Where(i=>i.OpCode.Code==Code.Stfld&&i.Operand is FieldReference f&&f.Name=="_centerPos").ToArray();
        if(centers.Length!=1||centers[0].Previous.OpCode.Code!=Code.Newobj||centers[0].Previous.Previous.Previous.OpCode.Code!=Code.Ldc_R4
            ||(float)centers[0].Previous.Previous.Previous.Operand!=0)throw new InvalidDataException("Native center Y changed");
        void Inputs(MethodDefinition method)
        {
            var init=method.Body.Instructions.Single(i=>i.Operand is MethodReference m&&m.DeclaringType.Name=="IVariableMovementDataProvider"&&m.Name=="Init");
            if(init.Previous.Operand is not MethodReference forward||forward.Name!="get_forward"||forward.DeclaringType.FullName!="UnityEngine.Vector3"
                ||init.Previous.Previous.Operand is not MethodReference center||center.Name!="get_centerPos")throw new InvalidDataException("Native movement frame input changed");
            var right=method.Body.Instructions.Single(i=>i.Operand is MethodReference m&&m.DeclaringType.Name=="BeatmapObjectSpawnMovementData"&&m.Name=="Init");
            if(right.Previous.Operand is not MethodReference vector||vector.Name!="get_right"||vector.DeclaringType.FullName!="UnityEngine.Vector3")throw new InvalidDataException("Native right vector changed");
        }
        Inputs(main.Types.Single(t=>t.Name=="BeatmapObjectSpawnController").Methods.Single(m=>m.Name=="Start"));
        using var extension=ModuleDefinition.ReadModule(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"));
        Inputs(extension.Types.Single(t=>t.Name=="InitializedSpawnMovementData").Methods.Single(m=>m.IsConstructor&&!m.IsStatic));
        var head=main.Types.Single(t=>t.Name=="PlayerTransforms");int zWrites=0;
        foreach(var method in head.Methods.Where(m=>m.HasBody))foreach(var i in method.Body.Instructions)
        {
            if(i.Operand is not FieldReference f||f.Name!="_headPseudoLocalZOnlyPos")continue;
            if(i.OpCode.Code==Code.Stfld)throw new InvalidDataException("Whole head Z vector assignment changed");
            if(i.OpCode.Code!=Code.Ldflda)continue;
            var last=i;for(int n=0;n<4&&last.Next!=null;n++){last=last.Next;if(last.OpCode.Code==Code.Stfld)break;}
            if(last.OpCode.Code!=Code.Stfld||last.Operand is not FieldReference component||component.DeclaringType.FullName!="UnityEngine.Vector3"||component.Name!="z")throw new InvalidDataException("Head projection writes another component");
            zWrites++;
        }
        if(zWrites!=2)throw new InvalidDataException("Head projection writer count changed");
        return new{mainSha256=Comparison.HashFile(file),extensionSha256=Comparison.HashFile(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll")),startupPaths=2,centerY=0,forward="Vector3.forward",right="Vector3.right",headComponentWrites="Z only",zWrites,
            scope="Pinned source initialization and head projection audit; runtime scene parenting and Transform matrices are not proved"};
    }
}
