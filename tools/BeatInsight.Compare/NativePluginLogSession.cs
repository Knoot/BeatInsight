using System.Reflection;
using System.Reflection.Emit;

namespace BeatInsight.Compare;

// CLI-only logger receiver for direct native calls outside plugin startup.
public sealed class NativePluginLogSession:IDisposable
{
    static NativePluginLogSession? current;
    readonly List<(FieldInfo Field,object? Previous)> previous=new();
    readonly List<string> messages=new();
    public IReadOnlyList<string> Messages=>messages;
    public void Clear()=>messages.Clear();
    public static void Record(string message)=>(current??throw new InvalidOperationException("No native logger session")).messages.Add(message);
    internal NativePluginLogSession(params Assembly[] plugins)
    {
        if(current!=null)throw new InvalidOperationException("Nested native logger session");
        current=this;
        try
        {
            foreach(var plugin in plugins)
            {
                var field=plugin.GetType(plugin.GetName().Name+".Plugin",true)!.GetField("<Log>k__BackingField",BindingFlags.NonPublic|BindingFlags.Static)!;
                var log=field.FieldType.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance).Single(m=>m.Name=="Log"&&m.IsAbstract);
                if(log.GetParameters().Length!=2||log.GetParameters()[1].ParameterType!=typeof(string))throw new InvalidDataException("Native logger ABI changed");
                var assembly=AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("BeatInsight.NativeProbeLogger"),AssemblyBuilderAccess.RunAndCollect);
                var type=assembly.DefineDynamicModule("Logger").DefineType("ProbeLogger",TypeAttributes.Public,field.FieldType);
                type.DefineDefaultConstructor(MethodAttributes.Public);
                var method=type.DefineMethod(log.Name,MethodAttributes.Public|MethodAttributes.Virtual,typeof(void),log.GetParameters().Select(p=>p.ParameterType).ToArray());
                var il=method.GetILGenerator();il.Emit(OpCodes.Ldarg_2);il.Emit(OpCodes.Call,typeof(NativePluginLogSession).GetMethod(nameof(Record))!);il.Emit(OpCodes.Ret);
                type.DefineMethodOverride(method,log);
                var logger=Activator.CreateInstance(type.CreateType()!)!;
                previous.Add((field,field.GetValue(null)));field.SetValue(null,logger);
            }
        }
        catch{Dispose();throw;}
    }
    public void Dispose()
    {
        if(current!=this)return;
        try{foreach(var item in previous.AsEnumerable().Reverse())item.Field.SetValue(null,item.Previous);}
        finally{previous.Clear();current=null;}
    }
}
