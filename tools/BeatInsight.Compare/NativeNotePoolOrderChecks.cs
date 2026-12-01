using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;

namespace BeatInsight.Compare;

// Execute the installed managed pool chain; native activation/parenting are recording endpoints.
static class NativeNotePoolOrderChecks
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    sealed class Host
    {
        public GameObject Object=null!;
        public Transform Transform=null!,Original=null!;
        public Transform? Parent;
        public bool Active=true;
        public readonly List<string> Trace=new();
    }
    static Host? host;
    static Host Current=>host??throw new InvalidOperationException("No pool order host");
    static GameObject ObjectOf(Component component)=>Current.Object;
    static Transform TransformOf(Component component)=>Current.Transform;
    static Transform? ParentOf(Transform transform)=>Current.Parent;
    static bool Different(UnityEngine.Object? a,UnityEngine.Object? b)=>!ReferenceEquals(a,b);
    static void SetActive(GameObject go,bool value)
    {
        if(!ReferenceEquals(go,Current.Object)||value)throw new InvalidDataException("Unexpected pool activation");
        Current.Active=false;Current.Trace.Add("inactive");
    }
    static void SetParent(Transform transform,Transform? parent,bool stays)
    {
        if(!ReferenceEquals(transform,Current.Transform)||!ReferenceEquals(parent,Current.Original)||stays)
            throw new InvalidDataException("Unexpected pool parenting");
        Current.Parent=parent;Current.Trace.Add("parent");
    }
    static FieldInfo Field(Type type,string name)
    {
        for(Type? t=type;t!=null;t=t.BaseType)if(t.GetField(name,Flags|BindingFlags.DeclaredOnly) is {} f)return f;
        throw new MissingFieldException(type.FullName,name);
    }
    static IEnumerable<FieldInfo> Fields(Type type)=>type.GetFields(Flags|BindingFlags.DeclaredOnly)
        .Concat(type.BaseType==null?Array.Empty<FieldInfo>():Fields(type.BaseType));

    internal static object Run(string gameRoot,object controller,NoteData note,GameObject go,bool changedParent,Action cleanup)
    {
        if(host!=null)throw new InvalidOperationException("Pool order host is not reentrant");
        foreach(var pin in new[]{("Main","A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E"),
            ("HMLib","4BA503EB0EF17CDA98EA16934ADA758A05BE0297BDFD46CACF6D06E41B752925"),
            ("Zenject","2031FF13D801ACCF409E3F4D02ADB9C61AA7A07DA8E23A8A7F996716D0E82E49")})
            if(Comparison.HashFile(Path.Combine(gameRoot,"Beat Saber_Data/Managed",pin.Item1+".dll"))!=pin.Item2)
                throw new InvalidDataException("Reinspect changed component pool chain: "+pin.Item1);
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        var basic=main.GetType("BasicBeatmapObjectManager",true)!;
        var managerType=basic.BaseType!;var manager=RuntimeHelpers.GetUninitializedObject(basic);
        var controllerType=controller.GetType();var noteType=main.GetType("NoteController",true)!;
        Field(controllerType,"_noteData").SetValue(controller,note);
        foreach(var field in Fields(controllerType).Where(f=>f.FieldType.Name.StartsWith("LazyCopyHashSet`",StringComparison.Ordinal)))
            field.SetValue(controller,Activator.CreateInstance(field.FieldType,true));
        var activeField=Field(managerType,"_allBeatmapObjects");var objects=(IList)Activator.CreateInstance(activeField.FieldType)!;
        objects.Add(controller);activeField.SetValue(manager,objects);
        var containerField=Field(basic,controllerType.Name=="BombNoteController"?"_bombNotePoolContainer":"_basicGameNotePoolContainer");
        var containerType=containerField.FieldType;
        var poolType=controllerType.GetNestedType("Pool",BindingFlags.Public|BindingFlags.NonPublic)!;
        var pool=Activator.CreateInstance(poolType,true)!;
        Field(poolType,"_activeCount").SetValue(pool,1);
        var settingsField=Field(poolType,"_settings");var settings=RuntimeHelpers.GetUninitializedObject(settingsField.FieldType);
        Field(settings.GetType(),"MaxSize").SetValue(settings,10);settingsField.SetValue(pool,settings);
        var inactiveField=Field(poolType,"_inactiveItems");var stack=Activator.CreateInstance(inactiveField.FieldType)!;inactiveField.SetValue(pool,stack);
        var container=Activator.CreateInstance(containerType,Flags,null,new[]{pool},null)!;containerField.SetValue(manager,container);
        var containerActive=Field(containerType,"_activeItems").GetValue(container)!;
        containerActive.GetType().GetMethod("Add")!.Invoke(containerActive,new[]{controller});
        var state=new Host{Object=go,Transform=(Transform)RuntimeHelpers.GetUninitializedObject(typeof(Transform)),Original=(Transform)RuntimeHelpers.GetUninitializedObject(typeof(Transform))};
        state.Parent=changedParent?(Transform)RuntimeHelpers.GetUninitializedObject(typeof(Transform)):state.Original;
        Field(poolType,"_originalParent").SetValue(pool,state.Original);
        var identity=typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!;
        var mono=poolType.BaseType!;
        var onDespawn=InstalledTranspilerCompiler.Compile(mono.GetMethod("OnDespawned",Flags|BindingFlags.DeclaredOnly)!,identity,(code,operand)=>
        {
            if(operand is not MethodInfo m)return(code,operand);
            string? name=(m.DeclaringType!.FullName,m.Name) switch
            {
                ("UnityEngine.Component","get_gameObject")=>nameof(ObjectOf),
                ("UnityEngine.Component","get_transform")=>nameof(TransformOf),
                ("UnityEngine.GameObject","SetActive")=>nameof(SetActive),
                ("UnityEngine.Transform","get_parent")=>nameof(ParentOf),
                ("UnityEngine.Transform","SetParent")=>nameof(SetParent),
                ("UnityEngine.Object","op_Inequality")=>nameof(Different),_=>null
            };
            return name==null?(code,operand):(OpCodes.Call,typeof(NativeNotePoolOrderChecks).GetMethod(name,Flags)!);
        }).Method;
        var baseDespawn=poolType.GetMethods(Flags).Single(m=>m.Name=="Despawn"&&m.GetParameters().Length==1&&m.GetParameters()[0].ParameterType==controllerType);
        var poolDespawn=InstalledTranspilerCompiler.Compile(baseDespawn,identity,(code,operand)=>operand is MethodInfo m&&m.Name=="OnDespawned"?(OpCodes.Call,(object?)onDespawn):(code,operand)).Method;
        var poolInterface=containerType.GetConstructors(Flags).Single().GetParameters()[0].ParameterType;
        var bridge=new DynamicMethod("ControlledPoolInterfaceDespawn",typeof(void),new[]{poolInterface,controllerType},typeof(NativeNotePoolOrderChecks).Module,true);
        var il=bridge.GetILGenerator();il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Castclass,baseDespawn.DeclaringType!);il.Emit(OpCodes.Ldarg_1);il.Emit(OpCodes.Call,poolDespawn);il.Emit(OpCodes.Ret);
        var containerDespawn=InstalledTranspilerCompiler.Compile(containerType.GetMethod("Despawn",Flags)!,identity,
            (code,operand)=>operand is MethodInfo m&&m.Name=="Despawn"?(OpCodes.Call,(object?)bridge):(code,operand)).Method;
        var internalMethod=basic.GetMethods(Flags).Single(m=>m.Name=="DespawnInternal"&&m.GetParameters()[0].ParameterType==noteType);
        var internalDespawn=InstalledTranspilerCompiler.Compile(internalMethod,identity,(code,operand)=>operand is MethodInfo m&&m.DeclaringType==containerType&&m.Name=="Despawn"?(OpCodes.Call,(object?)containerDespawn):(code,operand)).Method;
        var managerDespawn=InstalledTranspilerCompiler.Compile(managerType.GetMethods(Flags).Single(m=>m.Name=="Despawn"&&m.GetParameters()[0].ParameterType==noteType),identity,
            (code,operand)=>operand is MethodInfo m&&m.Name=="DespawnInternal"&&m.GetParameters()[0].ParameterType==noteType?(OpCodes.Call,(object?)internalDespawn):(code,operand)).Method;
        int cases=0,failed=0;var failures=new List<string>();
        void Check(string name,bool pass){cases++;if(!pass){failed++;failures.Add(name);}}
        host=state;
        try
        {
            managerType.GetMethod("SetNoteControllerEventCallbacks",Flags)!.Invoke(manager,new[]{controller});
            managerType.GetEvent("noteWasDespawnedEvent",Flags)!.AddEventHandler(manager,(Action<object>)(value=>
            {
                state.Trace.Add("notification");
                Check("notification-retains-source-noteData",ReferenceEquals(Field(controllerType,"_noteData").GetValue(controller),note));
                Check("notification-after-inactive-and-manager-removal",!state.Active&&objects.Count==0&&ReferenceEquals(value,controller));
                Check("notification-after-pool-return",(int)Field(poolType,"_activeCount").GetValue(pool)! ==0&&ReferenceEquals(((IEnumerable)stack).Cast<object>().Single(),controller));
                cleanup();state.Trace.Add("cleanup");
            }));
            managerDespawn.Invoke(null,new[]{manager,controller});
            Check("pool-does-not-clear-noteData",ReferenceEquals(Field(controllerType,"_noteData").GetValue(controller),note));
            Check("pool-restores-original-parent",ReferenceEquals(state.Parent,state.Original));
            Check("container-removes-active-object",((IEnumerable)containerType.GetProperty("activeItems",Flags)!.GetValue(container)!).Cast<object>().Count()==0);
            Check("native-order",state.Trace.SequenceEqual(changedParent?new[]{"inactive","parent","notification","cleanup"}:new[]{"inactive","notification","cleanup"}));
            return new{cases,failed,failures,changedParent,controller=controllerType.Name,trace=state.Trace.ToArray(),
                scope="copied actual manager Despawn/Basic DespawnInternal/container Despawn/MemoryPoolBase Despawn/MonoMemoryPool OnDespawned; real pool/container state and manager notification; pool interface/virtual edges route to copied bodies; Unity SetActive/parenting are recording endpoints, so OnDisable and arbitrary mod callbacks are not executed; max-size shrink, pool spawning and physical Unity lifecycle excluded"};
        }
        finally{host=null;}
    }
}
