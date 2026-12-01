using Mono.Cecil;
using Mono.Cecil.Cil;

namespace BeatInsight.Compare;

static class NoodleArcProviderChecks
{
    static IEnumerable<TypeDefinition> All(IEnumerable<TypeDefinition> types)
        =>types.SelectMany(t=>new[]{t}.Concat(All(t.NestedTypes)));
    internal static object Audit(string gameRoot)
    {
        string mainPath=Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll");
        if(Comparison.HashFile(mainPath)!="A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E")throw new InvalidDataException("Arc injection assembly changed");
        using var main=ModuleDefinition.ReadModule(mainPath);
        var fields=new[]{"SliderMovement","SliderController"}.Select(name=>main.Types.Single(t=>t.Name==name).Fields.Single(f=>f.Name=="_variableMovementDataProvider")).ToArray();
        foreach(var field in fields)
            if(field.FieldType.FullName!="IVariableMovementDataProvider"||!field.CustomAttributes.Any(a=>a.AttributeType.FullName=="Zenject.InjectAttribute"))throw new InvalidDataException("Arc provider injection changed");
        var binding=main.Types.Single(t=>t.Name=="GameplayCoreInstaller").Methods.Single(m=>m.Name=="InstallBindings").Body.Instructions
            .Single(i=>i.Operand is GenericInstanceMethod call&&call.Name=="BindInterfacesAndSelfTo"&&call.GenericArguments.SingleOrDefault()?.Name=="VariableMovementDataProvider");
        if(binding.Next.Operand is not MethodReference singleton||singleton.Name!="AsSingle"||binding.Next.Next.OpCode.Code!=Code.Pop)throw new InvalidDataException("Shared movement binding changed");
        var evidence=new List<object>();
        foreach(string name in new[]{"NoodleExtensions","Heck","Chroma"})
        {
            string path=Path.Combine(gameRoot,"Plugins",name+".dll");
            using var module=ModuleDefinition.ReadModule(path);
            int reads=0;
            foreach(var method in All(module.Types).SelectMany(t=>t.Methods).Where(m=>m.HasBody))
            foreach(var instruction in method.Body.Instructions)
            {
                if(instruction.Operand is FieldReference target&&fields.Any(f=>target.DeclaringType.Name==f.DeclaringType.Name&&target.Name==f.Name))
                {
                    if(instruction.OpCode.Code!=Code.Ldfld)throw new InvalidDataException("Extension writes or exposes arc provider address");
                    reads++;
                }
                if(method.DeclaringType.Name.Contains("Slider",StringComparison.Ordinal)&&method.Parameters.Any(p=>p.ParameterType is ByReferenceType reference&&reference.ElementType.Name=="IVariableMovementDataProvider"))
                    throw new InvalidDataException("Slider patch receives provider by reference");
            }
            evidence.Add(new{name,sha256=Comparison.HashFile(path),directReads=reads,directWrites=0,sliderProviderRefParameters=0});
        }
        return new{mainSha256=Comparison.HashFile(mainPath),fields=fields.Select(f=>f.FullName).ToArray(),binding="GameplayCoreInstaller.BindInterfacesAndSelfTo<VariableMovementDataProvider>().AsSingle()",extensions=evidence,
            scope="Pinned injection field and shared binding; known extension direct field uses and Slider provider-ref parameters. Reflection/detours by arbitrary other mods and full Unity injection lifecycle are not proved."};
    }
}
