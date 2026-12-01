using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace BeatInsight.Compare;

public class ControlledNoteEventObserver : DispatchProxy
{
    public Action Notify=null!;
    protected override object? Invoke(MethodInfo? method,object?[]? args){Notify();return null;}
}

// Actual manager handlers and managed removal; pool backend is a recording endpoint.
static class NoodleNoteManagerChecks
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static List<string>? trace;
    static void Backend(object manager,object note)=>trace!.Add("backend");
    static IEnumerable<FieldInfo> Fields(Type type)=>type.GetFields(Flags|BindingFlags.DeclaredOnly)
        .Concat(type.BaseType==null?Array.Empty<FieldInfo>():Fields(type.BaseType));

    public static object Run(string gameRoot)
    {
        if(Comparison.HashFile(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"))!="A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E")
            throw new InvalidDataException("Reinspect changed note manager lifecycle");
        if(trace!=null)throw new InvalidOperationException("Note manager host is not reentrant");
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        var managerType=main.GetType("BeatmapObjectManager",true)!;
        var concreteType=main.GetType("BasicBeatmapObjectManager",true)!;
        var noteType=main.GetType("NoteController",true)!;
        var identity=typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!;
        var despawn=managerType.GetMethods(Flags).Single(m=>m.Name=="Despawn"&&m.GetParameters()[0].ParameterType==noteType);
        var compiledDespawn=InstalledTranspilerCompiler.Compile(despawn,identity,(code,operand)=>
            operand is MethodInfo m&&m.DeclaringType==managerType&&m.Name=="DespawnInternal"&&m.GetParameters()[0].ParameterType==noteType
                ?(OpCodes.Call,typeof(NoodleNoteManagerChecks).GetMethod(nameof(Backend),BindingFlags.Static|BindingFlags.NonPublic)!):(code,operand)).Method;
        var methods=new Dictionary<string,MethodInfo>();
        foreach(string kind in new[]{"Missed","DidFinishJump","WasCut","DidDissolve"})
        {
            string name=kind=="Missed"?"HandleNoteControllerNoteWasMissed":"HandleNoteControllerNote"+kind;
            var method=managerType.GetMethod(name,Flags)!;
            methods[kind]=InstalledTranspilerCompiler.Compile(method,identity,(code,operand)=>Equals(operand,despawn)?(OpCodes.Call,(object?)compiledDespawn):(code,operand)).Method;
        }
        var setCallbacks=managerType.GetMethod("SetNoteControllerEventCallbacks",Flags)!;
        var dispatchers=new Dictionary<string,MethodInfo>();
        foreach(var pair in new[]{(Kind:"Missed",Method:"SendNoteWasMissedEvent",Interface:"INoteControllerNoteWasMissedEvent"),
            (Kind:"WasCut",Method:"SendNoteWasCutEvent",Interface:"INoteControllerNoteWasCutEvent"),
            (Kind:"DidFinishJump",Method:"HandleNoteDidFinishJump",Interface:"INoteControllerNoteDidFinishJumpEvent")})
        {
            var listener=main.GetType(pair.Interface,true)!;var invoke=listener.GetMethods().Single();
            var bridge=new DynamicMethod("ControlledManagerDispatch"+pair.Kind,typeof(void),new[]{listener}.Concat(invoke.GetParameters().Select(p=>p.ParameterType)).ToArray(),typeof(NoodleNoteManagerChecks).Module,true);
            var il=bridge.GetILGenerator();var managerBranch=il.DefineLabel();
            // Preserve real dispatch for other listeners. Only the manager edge
            // enters the copied handler with a controlled pool backend.
            il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Isinst,managerType);il.Emit(OpCodes.Dup);il.Emit(OpCodes.Brtrue,managerBranch);il.Emit(OpCodes.Pop);
            for(int i=0;i<=invoke.GetParameters().Length;i++)il.Emit(OpCodes.Ldarg,i);
            il.Emit(OpCodes.Callvirt,invoke);il.Emit(OpCodes.Ret);il.MarkLabel(managerBranch);
            for(int i=1;i<=invoke.GetParameters().Length;i++)il.Emit(OpCodes.Ldarg,i);
            il.Emit(OpCodes.Call,methods[pair.Kind]);il.Emit(OpCodes.Ret);
            dispatchers[pair.Kind]=InstalledTranspilerCompiler.Compile(noteType.GetMethod(pair.Method,Flags)!,identity,
                (code,operand)=>Equals(operand,invoke)?(OpCodes.Call,(object?)bridge):(code,operand),exceptionBlocks:true).Method;
        }
        var activeField=managerType.GetField("_allBeatmapObjects",Flags)!;
        int cases=0,failed=0,scenarios=0;var failures=new List<object>();
        void Check(string kind,bool pass){cases++;if(!pass){failed++;failures.Add(new{kind,scenario=scenarios});}}
        trace=new List<string>();
        try
        {
            foreach(string controllerType in new[]{"GameNoteController","BombNoteController"})foreach(bool duplicateBinding in new[]{false,true})
            foreach(bool dispatch in new[]{false,true})foreach(bool observer in dispatch?new[]{false,true}:new[]{false})
            foreach(bool observerFirst in observer?new[]{false,true}:new[]{false})
            foreach(string kind in methods.Keys)
            {
                if(dispatch&&kind=="DidDissolve")continue;
                scenarios++;trace.Clear();
                var manager=RuntimeHelpers.GetUninitializedObject(concreteType);
                var note=RuntimeHelpers.GetUninitializedObject(main.GetType(controllerType,true)!);
                var sets=Fields(note.GetType()).Where(f=>f.FieldType.Name.StartsWith("LazyCopyHashSet`",StringComparison.Ordinal)).ToArray();
                foreach(var field in sets)field.SetValue(note,Activator.CreateInstance(field.FieldType,true));
                int CallbackCount()=>sets.Sum(f=>((IEnumerable)f.FieldType.GetProperty("items",Flags)!.GetValue(f.GetValue(note))!).Cast<object>().Count());
                var objects=(IList)Activator.CreateInstance(activeField.FieldType)!;objects.Add(note);activeField.SetValue(manager,objects);
                int observations=0;
                Action addObserver=()=>{};
                if(observer)
                {
                    string listenerName=kind=="Missed"?"INoteControllerNoteWasMissedEvent":kind=="WasCut"?"INoteControllerNoteWasCutEvent":"INoteControllerNoteDidFinishJumpEvent";
                    var listener=main.GetType(listenerName,true)!;
                    var proxy=(ControlledNoteEventObserver)DispatchProxy.Create(listener,typeof(ControlledNoteEventObserver));proxy.Notify=()=>observations++;
                    var field=sets.Single(f=>f.FieldType.GenericTypeArguments[0]==listener);
                    addObserver=()=>field.FieldType.GetMethod("Add",Flags)!.Invoke(field.GetValue(note),new object[]{proxy});
                }
                managerType.GetEvent("noteWasMissedEvent",Flags)!.AddEventHandler(manager,(Action<object>)(_=>trace.Add("miss")));
                managerType.GetEvent("noteWasDespawnedEvent",Flags)!.AddEventHandler(manager,(Action<object>)(_=>trace.Add("despawn-event")));
                var cutEvent=managerType.GetEvent("noteWasCutEvent",Flags)!;
                // Install a delegate with the exact byref signature; only record the event.
                var invoke=cutEvent.EventHandlerType!.GetMethod("Invoke")!;
                var cut=new DynamicMethod("ControlledCutEvent",typeof(void),invoke.GetParameters().Select(p=>p.ParameterType).ToArray(),typeof(NoodleNoteManagerChecks).Module,true);
                var il=cut.GetILGenerator();il.Emit(OpCodes.Call,typeof(NoodleNoteManagerChecks).GetMethod(nameof(Cut),BindingFlags.Static|BindingFlags.NonPublic)!);il.Emit(OpCodes.Ret);
                cutEvent.AddEventHandler(manager,cut.CreateDelegate(cutEvent.EventHandlerType));
                if(observerFirst)addObserver();
                setCallbacks.Invoke(manager,new object[]{note});if(duplicateBinding)setCallbacks.Invoke(manager,new object[]{note});
                if(!observerFirst)addObserver();
                int observerCount=observer?1:0;
                Check("registration-is-deduplicated",CallbackCount()==6+observerCount);
                object?[] args=kind=="WasCut"?new object?[]{manager,note,Activator.CreateInstance(invoke.GetParameters()[1].ParameterType.GetElementType()!)}:new object?[]{manager,note};
                void Deliver(string eventKind,object?[] arguments)
                {
                    if(dispatch)dispatchers[eventKind].Invoke(null,arguments.Skip(1).ToArray());
                    else methods[eventKind].Invoke(null,arguments);
                }
                Deliver(kind,args);
                bool missed=kind=="Missed";
                Check("miss-keeps-object-others-remove",objects.Count==(missed?1:0));
                Check("miss-keeps-subscriptions-others-remove",CallbackCount()==(missed?6:0)+observerCount);
                var expected=missed?new[]{"miss"}:kind=="WasCut"?new[]{"cut","backend","despawn-event"}:new[]{"backend","despawn-event"};
                Check("native-manager-event-order",trace.SequenceEqual(expected));
                if(missed)
                {
                    Deliver(kind,args);
                    Check("repeated-miss-still-does-not-despawn",objects.Count==1&&CallbackCount()==6+observerCount&&trace.SequenceEqual(new[]{"miss","miss"}));
                    Deliver("DidFinishJump",new object[]{manager,note});
                    Check("miss-then-finish-removes-object-and-subscriptions",objects.Count==0&&CallbackCount()==observerCount&&trace.SequenceEqual(new[]{"miss","miss","backend","despawn-event"}));
                }
                if(dispatch)
                {
                    var saved=trace.ToArray();Deliver(kind,args);
                    Check("post-despawn-dispatch-does-not-reach-manager",trace.SequenceEqual(saved)&&objects.Count==0&&CallbackCount()==observerCount);
                    Check("other-observer-survives-manager-removal",observations==(observer?(missed?3:2):0));
                }
            }
            return new{schemaVersion=1,cases,failed,scenarios,failures,gameStarted=false,menuAdmissionChanged=false,
                scope="actual manager registration/handlers/managed Despawn plus NoteController Missed/Cut/Finish dispatch loops; only manager interface-call edge redirected to copied native handlers with recording DespawnInternal, other observer dispatch remains actual; concrete managed receivers without constructors, real callback sets/list/notifications and byref cut packet; direct Dissolve handler controls; no physical cut, Unity activation, Noodle hooks, renderer or actual pooling"};
        }
        finally{trace=null;}
    }
    static void Cut()=>trace!.Add("cut");
}
