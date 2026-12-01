using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;

namespace BeatInsight.Compare;

// Installed arithmetic and dispatch; Transform writes are recorded, never applied in Unity.
static class NoodleParentTransformChecks
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static Host? active;
    sealed class Host
    {
        public readonly Transform Target=(Transform)RuntimeHelpers.GetUninitializedObject(typeof(Transform));
        public readonly List<(string Property,object Value)> Writes=new();
    }
    static Host Active=>active??throw new InvalidOperationException("No parent transform host");
    static Transform TransformOf(object owner)=>Active.Target;
    static void Write(Transform target,string key,object value)
    {
        if(!ReferenceEquals(target,Active.Target))throw new InvalidDataException("Unexpected transform receiver");
        Active.Writes.Add((key,value));
    }
    static void LocalPosition(Transform target,Vector3 value)=>Write(target,"localPosition",value);
    static void Position(Transform target,Vector3 value)=>Write(target,"position",value);
    static void Scale(Transform target,Vector3 value)=>Write(target,"scale",value);
    static void LocalRotation(Transform target,Quaternion value)=>Write(target,"localRotation",value);
    static void Rotation(Transform target,Quaternion value)=>Write(target,"rotation",value);
    static bool Close(Vector3 a,Vector3 b)=>Math.Abs(a.x-b.x)<1e-5&&Math.Abs(a.y-b.y)<1e-5&&Math.Abs(a.z-b.z)<1e-5;
    static bool Close(Quaternion a,Quaternion b)=>Math.Abs(a.x-b.x)<1e-5&&Math.Abs(a.y-b.y)<1e-5&&Math.Abs(a.z-b.z)<1e-5&&Math.Abs(a.w-b.w)<1e-5;
    static Vector3 Mirror(Vector3 value,bool mirror)=>new(mirror?-value.x:value.x,value.y,value.z);
    static Quaternion Mirror(Quaternion value,bool mirror)=>new(value.x,mirror?-value.y:value.y,mirror?-value.z:value.z,value.w);

    public static object Run()
    {
        if(active!=null)throw new InvalidOperationException("Parent transform host is not reentrant");
        var heck=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Heck"));
        var track=heck.GetType("Heck.Animation.Track",true)!;
        var controllerType=heck.GetType("Heck.Animation.Transform.TransformController",true)!;
        var dataType=heck.GetType("Heck.Animation.Transform.TransformData",true)!;
        var property=heck.GetType("Heck.Animation.Property`1",true)!;
        var listType=typeof(List<>).MakeGenericType(track);
        var identity=typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!;
        (OpCode,object?) Rewrite(OpCode code,object? operand)
        {
            if(operand is not MethodInfo method)return(code,operand);
            string? replacement=(method.DeclaringType!.FullName,method.Name) switch
            {
                ("UnityEngine.Component","get_transform")=>nameof(TransformOf),
                ("UnityEngine.Transform","set_localPosition")=>nameof(LocalPosition),
                ("UnityEngine.Transform","set_position")=>nameof(Position),
                ("UnityEngine.Transform","set_localScale")=>nameof(Scale),
                ("UnityEngine.Transform","set_localRotation")=>nameof(LocalRotation),
                ("UnityEngine.Transform","set_rotation")=>nameof(Rotation),
                _=>null
            };
            if(replacement!=null)return(OpCodes.Call,typeof(NoodleParentTransformChecks).GetMethod(replacement,Flags)!);
            if(method.DeclaringType==typeof(Transform)||method.DeclaringType==typeof(Component))
                throw new InvalidDataException("Unexpected parent transform endpoint: "+method.Name);
            return(code,operand);
        }
        var update=InstalledTranspilerCompiler.Compile(controllerType.GetMethod("UpdatePos",Flags)!,identity,Rewrite,exceptionBlocks:true).Method;
        var parentChanged=InstalledTranspilerCompiler.Compile(controllerType.GetMethod("OnTransformParentChanged",Flags)!,identity,
            (code,operand)=>operand is MethodInfo m&&m.DeclaringType==controllerType&&m.Name=="UpdatePos"?(OpCodes.Call,(object?)update):(code,operand)).Method;
        var apply=InstalledTranspilerCompiler.Compile(dataType.GetMethods(Flags).Single(m=>m.Name=="Apply"&&m.IsStatic&&m.GetParameters().Length==7),identity,Rewrite).Method;
        var instanceApply=new Dictionary<int,DynamicMethod>();
        foreach(int parameters in new[]{2,3})
        {
            var method=dataType.GetMethods(Flags).Single(m=>m.Name=="Apply"&&!m.IsStatic&&m.GetParameters().Length==parameters);
            instanceApply.Add(parameters,InstalledTranspilerCompiler.Compile(method,identity,(code,operand)=>
            {
                // Compiler exposes a value-type receiver as a value argument. Preserve
                // original readonly getter semantics by loading its address explicitly.
                if(code==OpCodes.Ldarg_0)return(OpCodes.Ldarga_S,(byte)0);
                if(operand is MethodInfo m&&m.DeclaringType==dataType&&m.Name=="Apply"&&m.IsStatic)
                    return(OpCodes.Call,(object?)apply);
                return Rewrite(code,operand);
            }).Method);
        }
        void Property(object receiver,string key,object value)
        {
            var type=property.MakeGenericType(value.GetType());var p=Activator.CreateInstance(type,true)!;
            type.GetProperty("Value",Flags)!.SetValue(p,value);
            ((IDictionary)track.GetField("_properties",Flags)!.GetValue(receiver)!)[key]=p;
        }
        int cases=0,failed=0,controllerCases=0,rotationCases=0,initialCases=0,parsedCases=0;var failures=new List<object>();
        void Check(string kind,bool pass){cases++;if(!pass){failed++;failures.Add(new{kind,controllerCases,initialCases});}}
        var host=new Host();active=host;
        try
        {
            foreach(bool v2 in new[]{false,true})foreach(bool mirror in new[]{false,true})foreach(int count in new[]{0,1,2,3})
            foreach(string mode in new[]{"none","world","local","both"})foreach(bool scales in new[]{false,true})
            {
                controllerCases++;host.Writes.Clear();
                var controller=RuntimeHelpers.GetUninitializedObject(controllerType);
                controllerType.GetField("_v2",Flags)!.SetValue(controller,v2);
                controllerType.GetField("_leftHanded",Flags)!.SetValue(controller,mirror);
                var tracks=(IList)Activator.CreateInstance(listType)!;
                Vector3 expectedWorld=new(0,0,0),expectedLocal=new(0,0,0),expectedScale=new(1,1,1);
                for(int i=0;i<count;i++)
                {
                    var t=Activator.CreateInstance(track,true)!;tracks.Add(t);
                    Vector3 world=new(2+i,3-i,-5+i),local=new(-1-i,4+i,7-i),scale=new(1+i,.5f,2);
                    if(mode is "world" or "both"){Property(t,"position",world);expectedWorld+=world;}
                    if(mode is "local" or "both"){Property(t,"localPosition",local);expectedLocal+=local;}
                    if(scales){Property(t,"scale",scale);expectedScale=new(expectedScale.x*scale.x,expectedScale.y*scale.y,expectedScale.z*scale.z);}
                }
                controllerType.GetProperty("Tracks",Flags)!.SetValue(controller,tracks);
                int notifications=0;Action notify=()=>notifications++;
                controllerType.GetEvent("PositionUpdated",Flags)!.AddEventHandler(controller,notify);
                controllerType.GetEvent("ScaleUpdated",Flags)!.AddEventHandler(controller,notify);
                update.Invoke(null,new[]{controller});
                string? selected=count==0||mode=="none"?null:mode=="world"?"position":"localPosition";
                var expected=Mirror(mode=="world"?expectedWorld:expectedLocal,mirror)*(v2?.6f:1f);
                var positionWrites=host.Writes.Where(w=>w.Property is "position" or "localPosition").ToArray();
                Check("controller-position-units-and-local-precedence",selected==null?positionWrites.Length==0:
                    positionWrites.Length==1&&positionWrites[0].Property==selected&&Close((Vector3)positionWrites[0].Value,expected));
                var scaleWrites=host.Writes.Where(w=>w.Property=="scale").ToArray();
                Check("controller-scale-multiplies-without-mirroring",scales&&count>0?
                    scaleWrites.Length==1&&Close((Vector3)scaleWrites[0].Value,expectedScale):scaleWrites.Length==0);
                Check("controller-notifies-on-present-properties",notifications==(selected!=null?1:0)+(scales&&count>0?1:0));
                var previousWrites=host.Writes.ToArray();int previousNotifications=notifications;
                host.Writes.Clear();notifications=0;parentChanged.Invoke(null,new[]{controller});
                Check("parent-change-reapplies-current-properties",host.Writes.SequenceEqual(previousWrites)&&notifications==previousNotifications);
                // Clearing values does not write identity: the previous host pose is not reset.
                foreach(object t in tracks)((IDictionary)track.GetField("_properties",Flags)!.GetValue(t)!).Clear();
                host.Writes.Clear();notifications=0;parentChanged.Invoke(null,new[]{controller});
                Check("cleared-properties-do-not-reset-pose",host.Writes.Count==0&&notifications==0);
            }
            foreach(bool v2 in new[]{false,true})foreach(bool mirror in new[]{false,true})foreach(int count in new[]{0,1,2,3})
            foreach(string mode in new[]{"none","world","local","both"})
            {
                rotationCases++;host.Writes.Clear();var controller=RuntimeHelpers.GetUninitializedObject(controllerType);
                controllerType.GetField("_v2",Flags)!.SetValue(controller,v2);
                controllerType.GetField("_leftHanded",Flags)!.SetValue(controller,mirror);
                var tracks=(IList)Activator.CreateInstance(listType)!;
                var expectedWorld=System.Numerics.Quaternion.Identity;var expectedLocal=System.Numerics.Quaternion.Identity;
                for(int i=0;i<count;i++)
                {
                    var t=Activator.CreateInstance(track,true)!;tracks.Add(t);
                    // Different axes make reversed multiplication observable.
                    var world=System.Numerics.Quaternion.CreateFromAxisAngle(i%2==0?System.Numerics.Vector3.UnitX:System.Numerics.Vector3.UnitY,.2f*(i+1));
                    var local=System.Numerics.Quaternion.CreateFromAxisAngle(i%2==0?System.Numerics.Vector3.UnitZ:System.Numerics.Vector3.UnitX,-.3f*(i+1));
                    if(mode is "world" or "both"){Property(t,"rotation",new Quaternion(world.X,world.Y,world.Z,world.W));expectedWorld*=world;}
                    if(mode is "local" or "both"){Property(t,"localRotation",new Quaternion(local.X,local.Y,local.Z,local.W));expectedLocal*=local;}
                }
                controllerType.GetProperty("Tracks",Flags)!.SetValue(controller,tracks);
                int notifications=0;Action notify=()=>notifications++;
                controllerType.GetEvent("RotationUpdated",Flags)!.AddEventHandler(controller,notify);
                update.Invoke(null,new[]{controller});
                var expected=mode=="world"?expectedWorld:expectedLocal;
                var writes=host.Writes.Where(w=>w.Property is "rotation" or "localRotation").ToArray();
                bool present=count>0&&mode!="none";
                Check("controller-rotation-composition-and-local-precedence",present?writes.Length==1&&writes[0].Property==(mode=="world"?"rotation":"localRotation")&&Close((Quaternion)writes[0].Value,Mirror(new Quaternion(expected.X,expected.Y,expected.Z,expected.W),mirror)):writes.Length==0);
                Check("controller-rotation-notifications",notifications==(present?1:0));
                var previousWrites=host.Writes.ToArray();host.Writes.Clear();notifications=0;parentChanged.Invoke(null,new[]{controller});
                Check("parent-change-reapplies-current-rotation",host.Writes.SequenceEqual(previousWrites)&&notifications==(present?1:0));
            }
            foreach(bool mirror in new[]{false,true})foreach(string mode in new[]{"none","world","local","both"})
            foreach(bool scale in new[]{false,true})foreach(bool rotation in new[]{false,true})
            {
                initialCases++;host.Writes.Clear();
                Vector3? world=mode is "world" or "both"?new Vector3(3,-2,7):null;
                Vector3? local=mode is "local" or "both"?new Vector3(-4,1,5):null;
                Vector3? size=scale?new Vector3(2,3,4):null;
                Quaternion? worldRotation=rotation?new Quaternion(.1f,.2f,.3f,.9f):null;
                Quaternion? localRotation=rotation&&mode is "local" or "both"?new Quaternion(.3f,.1f,.2f,.9f):null;
                apply.Invoke(null,new object?[]{host.Target,mirror,size,world,worldRotation,local,localRotation});
                var positions=host.Writes.Where(w=>w.Property is "position" or "localPosition").ToArray();
                Check("initial-transform-unit-positions-and-local-precedence",local.HasValue?
                    positions.Length==1&&positions[0].Property=="localPosition"&&Close((Vector3)positions[0].Value,Mirror(local.Value,mirror)):
                    world.HasValue?positions.Length==1&&positions[0].Property=="position"&&Close((Vector3)positions[0].Value,Mirror(world.Value,mirror)):positions.Length==0);
                var sizes=host.Writes.Where(w=>w.Property=="scale").ToArray();
                Check("initial-transform-scale-mirroring",size.HasValue?sizes.Length==1&&Close((Vector3)sizes[0].Value,Mirror(size.Value,mirror)):sizes.Length==0);
                var rotations=host.Writes.Where(w=>w.Property is "rotation" or "localRotation").ToArray();
                Check("initial-transform-rotation-local-precedence",rotation?rotations.Length==1&&rotations[0].Property==(localRotation.HasValue?"localRotation":"rotation")&&Close((Quaternion)rotations[0].Value,Mirror((localRotation??worldRotation)!.Value,mirror)):rotations.Length==0);
            }
            var custom=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("CustomJSONData"));
            var metadataType=custom.GetType("CustomJSONData.CustomBeatmap.CustomData",true)!;
            foreach(int major in new[]{2,3})foreach(bool mirror in new[]{false,true})foreach(string mode in new[]{"none","world","local","both"})
            foreach(bool scale in new[]{false,true})foreach(bool? convert in new bool?[]{null,false,true})
            {
                parsedCases++;host.Writes.Clear();string prefix=major==2?"_":"";
                var metadata=(IDictionary)Activator.CreateInstance(metadataType)!;
                if(mode is "world" or "both")metadata[prefix+"position"]=new List<object>{3f,-2f,7f};
                if(mode is "local" or "both")metadata[prefix+"localPosition"]=new List<object>{-4f,1f,5f};
                if(scale)metadata[prefix+"scale"]=new List<object>{2f,3f,4f};
                var data=Activator.CreateInstance(dataType,Flags,null,new object[]{metadata,major==2},null)!;
                if(convert.HasValue)instanceApply[3].Invoke(null,new object[]{data,host.Target,mirror,convert.Value});
                else instanceApply[2].Invoke(null,new object[]{data,host.Target,mirror});
                var positions=host.Writes.Where(w=>w.Property is "position" or "localPosition").ToArray();
                Vector3 expected=mode=="world"?new(3,-2,7):new(-4,1,5);
                expected=Mirror(expected,mirror)*(convert==true?.6f:1f);
                Check("parsed-initial-transform-converts-only-when-requested",mode=="none"?positions.Length==0:
                    positions.Length==1&&positions[0].Property==(mode=="world"?"position":"localPosition")&&Close((Vector3)positions[0].Value,expected));
                var sizes=host.Writes.Where(w=>w.Property=="scale").ToArray();
                Check("parsed-initial-transform-scale-not-unit-converted",scale?sizes.Length==1&&Close((Vector3)sizes[0].Value,Mirror(new Vector3(2,3,4),mirror)):sizes.Length==0);
            }
            var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
            var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
            Type[] callbackTypes={main.GetType("GameNoteController",true)!,main.GetType("BombNoteController",true)!,controllerType,
                noodle.GetType("NoodleExtensions.Animation.ParentObject",true)!,noodle.GetType("NoodleExtensions.Animation.PlayerTrack",true)!};
            bool HasDisable(Type type)=>type.GetMethods(Flags|BindingFlags.DeclaredOnly).Any(m=>m.Name=="OnDisable")||(type.BaseType!=null&&HasDisable(type.BaseType));
            foreach(var type in callbackTypes)Check("scoped-component-hierarchy-has-no-OnDisable",!HasDisable(type));
            return new{schemaVersion=1,cases,failed,controllerCases,rotationCases,initialCases,parsedCases,failures,
                noDisableHandlerTypes=callbackTypes.Select(t=>t.FullName).ToArray(),gameStarted=false,menuAdmissionChanged=false,
                scope="actual installed TransformController.UpdatePos, copied OnTransformParentChanged and all TransformData.Apply overloads with recording setters; actual v2/v3 vector metadata constructor; readonly value receiver adapted; scoped OnDisable hierarchy inventory excludes child/sibling/other-mod components; property merge/mirror, precedence, units and notifications; parent callback invoked explicitly, no native Unity dispatch/activation, parser Euler conversion, hierarchy composition or frame lifecycle"};
        }
        finally{active=null;}
    }
}
