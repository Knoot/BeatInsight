using Mono.Cecil;
using Mono.Cecil.Cil;

namespace BeatInsight.Compare;

static class NoodleArcConsumerChecks
{
    static readonly HashSet<string> NoteTypes=new(StringComparer.Ordinal){"NoteData","BeatmapDataItem","BeatmapObjectData","SliderData","NoteController"};
    static bool Mutates(Instruction instruction)=>instruction.Operand switch
    {
        FieldReference f=>NoteTypes.Contains(f.DeclaringType.Name)&&instruction.OpCode.Code is Code.Stfld or Code.Stsfld or Code.Ldflda or Code.Ldsflda,
        MethodReference m=>NoteTypes.Contains(m.DeclaringType.Name)&&!m.Name.StartsWith("get_",StringComparison.Ordinal),
        _=>false
    };
    internal static object Run(string gameRoot)
    {
        string mainPath=Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"),noodlePath=Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll");
        if(Comparison.HashFile(mainPath)!="A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E"
            ||Comparison.HashFile(noodlePath) is not ("FE50124E33631EED7ECB78EA1A19BB7EA64CC12974B0298DAD991672C2ABDA95" or "27AEA38F44F70D3E0EC4A1893E958BCC2FE3F5E4C6247FE780B331CB4C1F8B89"))throw new InvalidDataException("Reinspect changed arc consumers");
        using var main=ModuleDefinition.ReadModule(mainPath);using var noodle=ModuleDefinition.ReadModule(noodlePath);
        var methods=new List<MethodDefinition>();
        foreach(var spec in new[]{("SliderInitNoodlifier","CompareCustomData"),("SliderInitNoodlifier","Postfix"),("SliderUpdateNoodlifier","SliderUpdate"),("AnimationHelper","GetObjectOffset"),("AnimationHelper","GetDefinitePositionOffset")})
            methods.Add(noodle.Types.Single(t=>t.Name==spec.Item1).Methods.Single(m=>m.Name==spec.Item2));
        foreach(string name in new[]{"GetSliderSpawnData","GetGravityBase","GetNoteOffset","Get2DNoteOffset","HighestJumpPosYForLineLayer","LineYPosForLineLayer"})
            methods.Add(noodle.Types.Single(t=>t.Name=="SpawnDataManager").Methods.Single(m=>m.Name==name));
        methods.Add(noodle.Types.Single(t=>t.Name=="NoodleObjectData").Methods.Single(m=>m.Name=="GetTimeProperty"));
        methods.AddRange(main.Types.Single(t=>t.Name=="SliderController").Methods.Where(m=>m.HasBody));
        methods.AddRange(main.Types.Single(t=>t.Name=="SliderMovement").Methods.Where(m=>m.HasBody));
        var evidence=methods.Select(method=>new{method=method.FullName,noteMutationEdges=method.Body.Instructions.Where(Mutates).Select(i=>i.ToString()).ToArray()}).ToArray();
        if(evidence.Any(e=>e.noteMutationEdges.Length!=0))throw new InvalidDataException("Arc consumer directly mutates or exposes note data");
        var noteInit=noodle.Types.Single(t=>t.Name=="NoteInitNoodlifier").Methods.Single(m=>m.Name=="Postfix");
        var arcTypes=new HashSet<string>(StringComparer.Ordinal){"NoodleSliderData","SliderData","SliderController","SliderMovement"};
        bool ArcType(TypeReference type)=>arcTypes.Contains(type.Name)
            ||type is GenericInstanceType generic&&generic.GenericArguments.Any(ArcType)
            ||type is TypeSpecification specification&&ArcType(specification.ElementType);
        bool ArcReference(Instruction i)=>i.Operand switch
        {
            MethodReference m=>ArcType(m.DeclaringType)||ArcType(m.ReturnType)||m.Parameters.Any(p=>ArcType(p.ParameterType))
                ||m is GenericInstanceMethod generic&&generic.GenericArguments.Any(ArcType),
            FieldReference f=>ArcType(f.DeclaringType)||ArcType(f.FieldType),
            TypeReference t=>ArcType(t),_=>false
        };
        if(noteInit.Body.Instructions.Any(ArcReference))throw new InvalidDataException("Note Init directly depends on arc state");
        var fakeType=new TypeReference("","NoteData",noodle,noodle.TypeSystem.CoreLibrary);
        var fakeField=new FieldReference("consumer_probe",noodle.TypeSystem.Single,fakeType);
        var fakeMethod=new MethodReference("set_time",noodle.TypeSystem.Void,new TypeReference("","BeatmapDataItem",noodle,noodle.TypeSystem.CoreLibrary));
        int negativeControls=0;
        foreach(var instruction in new[]{Instruction.Create(OpCodes.Stfld,fakeField),Instruction.Create(OpCodes.Call,fakeMethod)})
        {if(!Mutates(instruction))throw new InvalidDataException("Consumer audit missed sensitivity control");negativeControls++;}
        var arcType=new TypeReference("","NoodleSliderData",noodle,noodle.TypeSystem.CoreLibrary);
        var genericRead=new GenericInstanceMethod(new MethodReference("Resolve",noodle.TypeSystem.Boolean,new TypeReference("","DataContext",noodle,noodle.TypeSystem.CoreLibrary)));
        genericRead.GenericArguments.Add(arcType);
        var byRefRead=new MethodReference("Read",noodle.TypeSystem.Void,new TypeReference("","DataContext",noodle,noodle.TypeSystem.CoreLibrary));
        byRefRead.Parameters.Add(new ParameterDefinition(new ByReferenceType(arcType)));
        foreach(var instruction in new[]{Instruction.Create(OpCodes.Call,genericRead),Instruction.Create(OpCodes.Call,byRefRead)})
        {if(!ArcReference(instruction))throw new InvalidDataException("Consumer audit missed generic/by-ref arc edge");negativeControls++;}
        return new{methods=evidence.Length,failed=0,negativeControls,evidence,noteInitArcReferences=0,mainSha256=Comparison.HashFile(mainPath),extensionSha256=Comparison.HashFile(noodlePath),menuAdmissionChanged=false,
            scope="Pinned direct IL edges only: arc update/init/helper and all base slider controller/movement methods have no NoteData/base-data mutation, address exposure or non-getter calls; Note Init postfix has no direct arc type edge. No transitive callee proof, shared Track ownership, event dispatch, arbitrary external patches or live scene claim. Diagnostic evidence, not a production admission rule."};
    }
}
