using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;
using Q=System.Numerics.Quaternion;
using V=System.Numerics.Vector3;

namespace BeatInsight.Compare;

// Stateful recording of local Transform endpoints, not an emulation of Unity hierarchy.
static class NoodleV2ParentPoseChecks
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    sealed class State
    {
        internal readonly Transform Target=(Transform)RuntimeHelpers.GetUninitializedObject(typeof(Transform));
        internal Vector3 Position,Scale=new(1,1,1);internal Quaternion Rotation=new(0,0,0,1);
        internal int Positions,Rotations,Scales;
        internal void ClearCounts(){Positions=0;Rotations=0;Scales=0;}
    }
    static State? active;
    static State Active=>active??throw new InvalidOperationException("No v2 parent pose host");
    static void BaseConstruct(object owner){}
    static Transform TransformOf(Component owner)=>Active.Target;
    static void Receiver(Transform target){if(!ReferenceEquals(target,Active.Target))throw new InvalidDataException("Unexpected parent pose receiver");}
    static Vector3 GetPosition(Transform target){Receiver(target);return Active.Position;}
    static Quaternion GetRotation(Transform target){Receiver(target);return Active.Rotation;}
    static void Position(Transform target,Vector3 value){Receiver(target);Active.Position=value;Active.Positions++;}
    static void Rotation(Transform target,Quaternion value){Receiver(target);Active.Rotation=value;Active.Rotations++;}
    static void Scale(Transform target,Vector3 value){Receiver(target);Active.Scale=value;Active.Scales++;}
    static bool Equal(UnityEngine.Object? a,UnityEngine.Object? b)=>ReferenceEquals(a,b);
    static bool Different(UnityEngine.Object? a,UnityEngine.Object? b)=>!ReferenceEquals(a,b);
    static Vector3 WorldPosition(Transform target)=>throw new InvalidOperationException("Outside controlled single-player local frame");
    static Quaternion WorldRotation(Transform target)=>throw new InvalidOperationException("Outside controlled single-player local frame");
    static void SetWorldPosition(Transform target,Vector3 value)=>throw new InvalidOperationException("Outside controlled single-player local frame");
    static void SetWorldRotation(Transform target,Quaternion value)=>throw new InvalidOperationException("Outside controlled single-player local frame");
    static Transform Find(Transform target,string name)=>throw new InvalidOperationException("Outside controlled single-player local frame");
    static Vector3 Native(V v)=>new(v.X,v.Y,v.Z);
    static Quaternion Native(Q q)=>new(q.X,q.Y,q.Z,q.W);
    static V Managed(Vector3 v)=>new(v.x,v.y,v.z);
    static Q Managed(Quaternion q)=>new(q.x,q.y,q.z,q.w);
    static V Mirror(V v,bool mirror)=>mirror?new(-v.X,v.Y,v.Z):v;
    static Q Mirror(Q q,bool mirror)=>mirror?new(q.X,-q.Y,-q.Z,q.W):q;
    static bool Close(Vector3 a,V b)=>Math.Abs(a.x-b.X)<1e-5&&Math.Abs(a.y-b.Y)<1e-5&&Math.Abs(a.z-b.Z)<1e-5;
    static bool Close(Quaternion a,Q b)=>Math.Abs(a.x-b.X)<1e-5&&Math.Abs(a.y-b.Y)<1e-5&&Math.Abs(a.z-b.Z)<1e-5&&Math.Abs(a.w-b.W)<1e-5;

    internal static object Run(string gameRoot)
    {
        if(active!=null)throw new InvalidOperationException("V2 parent pose host is not reentrant");
        string hash=Comparison.HashFile(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"));
        if(hash is not ("27AEA38F44F70D3E0EC4A1893E958BCC2FE3F5E4C6247FE780B331CB4C1F8B89" or "FE50124E33631EED7ECB78EA1A19BB7EA64CC12974B0298DAD991672C2ABDA95"))throw new InvalidDataException("Reinspect changed v2 parent pose consumer");
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
        var parentType=noodle.GetType("NoodleExtensions.Animation.ParentObject",true)!;
        var dataType=noodle.GetType("NoodleExtensions.NoodleParentTrackEventData",true)!;
        var transformDataType=heck.GetType("Heck.Animation.Transform.TransformData",true)!;
        var trackType=heck.GetType("Heck.Animation.Track",true)!;var propertyType=heck.GetType("Heck.Animation.Property`1",true)!;
        var identity=typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!;int constructorAdapters=0;
        (OpCode,object?) Rewrite(OpCode code,object? operand)
        {
            if(operand is ConstructorInfo ctor&&ctor.DeclaringType==typeof(MonoBehaviour))
            {constructorAdapters++;return(OpCodes.Call,typeof(NoodleV2ParentPoseChecks).GetMethod(nameof(BaseConstruct),Flags)!);}
            if(operand is not MethodInfo method)return(code,operand);
            string? name=(method.DeclaringType!.FullName,method.Name) switch
            {
                ("UnityEngine.Component","get_transform")=>nameof(TransformOf),
                ("UnityEngine.Transform","get_localPosition")=>nameof(GetPosition),
                ("UnityEngine.Transform","get_localRotation")=>nameof(GetRotation),
                ("UnityEngine.Transform","set_localPosition")=>nameof(Position),
                ("UnityEngine.Transform","set_localRotation")=>nameof(Rotation),
                ("UnityEngine.Transform","set_localScale")=>nameof(Scale),_=>null
            };
            if(name!=null)return(OpCodes.Call,typeof(NoodleV2ParentPoseChecks).GetMethod(name,Flags)!);
            if(method.DeclaringType==typeof(Transform)||method.DeclaringType==typeof(Component))throw new InvalidDataException("Unsubstituted v2 pose endpoint: "+method.Name);
            return(code,operand);
        }
        var construct=InstalledTranspilerCompiler.Compile(parentType.GetConstructors(Flags).Single(),identity,Rewrite).Method;
        if(constructorAdapters!=1)throw new InvalidDataException("Reinspect parent base-constructor endpoint");
        var apply=InstalledTranspilerCompiler.Compile(parentType.GetMethod("ApplyV2Transform",Flags)!,identity,Rewrite,exceptionBlocks:true).Method;
        var update=InstalledTranspilerCompiler.Compile(parentType.GetMethod("Update",Flags)!,identity,Rewrite,exceptionBlocks:true).Method;
        var playerType=noodle.GetType("NoodleExtensions.Animation.PlayerTrack",true)!;
        var playerUpdate=InstalledTranspilerCompiler.Compile(playerType.GetMethod("Update",Flags)!,identity,(code,operand)=>
        {
            if(operand is MethodInfo method)
            {
                string? name=(method.DeclaringType!.FullName,method.Name) switch
                {
                    ("UnityEngine.Object","op_Equality")=>nameof(Equal),("UnityEngine.Object","op_Inequality")=>nameof(Different),
                    ("UnityEngine.Transform","get_position")=>nameof(WorldPosition),("UnityEngine.Transform","get_rotation")=>nameof(WorldRotation),
                    ("UnityEngine.Transform","set_position")=>nameof(SetWorldPosition),("UnityEngine.Transform","set_rotation")=>nameof(SetWorldRotation),_=>null
                };
                if(method.DeclaringType==typeof(Transform)&&method.Name=="Find")name=nameof(Find);
                if(name!=null)return(OpCodes.Call,(object?)typeof(NoodleV2ParentPoseChecks).GetMethod(name,Flags)!);
            }
            return Rewrite(code,operand);
        },exceptionBlocks:true).Method;
        void Field(object receiver,string name,object? value)=>receiver.GetType().GetField(name,Flags)!.SetValue(receiver,value);
        void Property(object track,string name,object value)
        {
            var type=propertyType.MakeGenericType(value.GetType());var property=Activator.CreateInstance(type,true)!;
            type.GetProperty("Value",Flags)!.SetValue(property,value);((IDictionary)trackType.GetField("_properties",Flags)!.GetValue(track)!)[name]=property;
        }
        int cases=0,failed=0,scenarios=0,jointCases=0,identityCancellation=0;var failures=new List<object>();var counterexamples=new List<object>();var counterexampleKinds=new Dictionary<string,int>(StringComparer.Ordinal);object? initialRotationWitness=null;
        void Check(string name,bool pass){cases++;if(!pass){failed++;if(failures.Count<16)failures.Add(new{name,scenarios,jointCases,position=new[]{Active.Position.x,Active.Position.y,Active.Position.z},rotation=new[]{Active.Rotation.x,Active.Rotation.y,Active.Rotation.z,Active.Rotation.w}});}}
        try
        {
            foreach(bool initialPose in new[]{false,true})foreach(V? initialOffset in new V?[]{null,V.Zero,new V(-2,1,3)})
            foreach(Q? initialWorld in new Q?[]{null,Q.Identity,Q.CreateFromAxisAngle(V.UnitY,.35f)})
            foreach(Q? initialLocal in new Q?[]{null,Q.CreateFromAxisAngle(V.UnitX,-.2f)})foreach(V? initialScale in new V?[]{null,new V(2,.5f,3)})
            foreach(bool mirror in new[]{false,true})foreach(string mode in new[]{"none","position","world","all"})foreach(bool trackScale in new[]{false,true})
            {
                scenarios++;
                V capturedPosition=initialPose?new(4,-2,1):V.Zero,capturedScale=initialPose?new(.75f,2,1.5f):V.One;
                Q capturedRotation=initialPose?Q.CreateFromAxisAngle(V.UnitZ,.4f):Q.Identity;
                active=new State{Position=Native(capturedPosition),Rotation=Native(capturedRotation),Scale=Native(capturedScale)};
                var parent=RuntimeHelpers.GetUninitializedObject(parentType);construct.Invoke(null,new[]{parent});
                var track=Activator.CreateInstance(trackType,true)!;Field(parent,"_track",track);Field(parent,"_leftHanded",mirror);
                var data=RuntimeHelpers.GetUninitializedObject(dataType);var transformData=Activator.CreateInstance(transformDataType)!;
                Field(data,"<OffsetPosition>k__BackingField",initialOffset is {} p?Native(p):null);
                Field(data,"<WorldRotation>k__BackingField",initialWorld is {} w?Native(w):null);
                Field(transformData,"<LocalRotation>k__BackingField",initialLocal is {} l?Native(l):null);
                Field(transformData,"<Scale>k__BackingField",initialScale is {} s?Native(s):null);Field(data,"<TransformData>k__BackingField",transformData);
                apply.Invoke(null,new[]{parent,data});
                V start=initialOffset??V.Zero,size=initialScale??V.One;Q world=initialWorld??Q.Identity;
                Q local=initialWorld??Q.Identity;if(initialLocal is {} localValue)local=world*localValue;
                V appliedPosition=initialOffset is {} offset?offset*.6f:capturedPosition;
                Q appliedRotation=capturedRotation;
                if(initialWorld is {} rotation){appliedPosition=V.Transform(appliedPosition,rotation);appliedRotation=rotation;}
                if(initialLocal!=null)appliedRotation*=local;
                Check("apply-v2-position-and-preserved-input-read",Close(Active.Position,appliedPosition));
                Check("apply-v2-rotation-and-preserved-input-read",Close(Active.Rotation,appliedRotation));
                Check("apply-v2-scale-and-present-writes",Close(Active.Scale,initialScale??capturedScale)&&Active.Positions==(initialOffset.HasValue?1:0)+(initialWorld.HasValue?1:0)
                    &&Active.Rotations==(initialWorld.HasValue?1:0)+(initialLocal.HasValue?1:0)&&Active.Scales==(initialScale.HasValue?1:0));
                Check("apply-v2-stores-start-fields",Close((Vector3)parentType.GetField("_startPos",Flags)!.GetValue(parent)!,start)
                    &&Close((Quaternion)parentType.GetField("_startRot",Flags)!.GetValue(parent)!,world)&&Close((Quaternion)parentType.GetField("_startLocalRot",Flags)!.GetValue(parent)!,local)
                    &&Close((Vector3)parentType.GetField("_startScale",Flags)!.GetValue(parent)!,size));
                Property(track,"position",new Vector3(1000,1000,1000));Property(track,"localPosition",new Vector3(2000,2000,2000));Property(track,"rotation",Native(Q.CreateFromAxisAngle(V.UnitZ,1)));
                V? position=mode is "position" or "all"?new V(3,-4,7):null;
                Q? offsetRotation=mode is "world" or "all"?Q.CreateFromAxisAngle(V.UnitZ,.45f):null;
                Q? localRotation=mode=="all"?Q.CreateFromAxisAngle(V.UnitX,.2f):null;
                V scale=trackScale?new(.5f,3,2):V.One;
                if(position is {} tp)Property(track,"offsetPosition",Native(tp));if(offsetRotation is {} tw)Property(track,"offsetWorldRotation",Native(tw));
                if(localRotation is {} tl)Property(track,"localRotation",Native(tl));if(trackScale)Property(track,"scale",Native(scale));
                Active.ClearCounts();update.Invoke(null,new[]{parent});
                Q expectedWorld=world*Mirror(offsetRotation??Q.Identity,mirror);
                V expectedPosition=V.Transform((start+Mirror(position??V.Zero,mirror))*.6f,expectedWorld);
                Q expectedRotation=expectedWorld*local*Mirror(localRotation??Q.Identity,mirror);
                Check("v2-parent-update-position-composition",Close(Active.Position,expectedPosition));
                Check("v2-parent-update-rotation-order",Close(Active.Rotation,expectedRotation));
                Check("v2-parent-update-scale-without-mirror",Close(Active.Scale,size*scale));
                Check("v2-parent-update-writes-all-three-locals",Active.Positions==1&&Active.Rotations==1&&Active.Scales==1);
                if(!initialPose&&!initialOffset.HasValue&&initialWorld.HasValue&&initialWorld.Value!=Q.Identity&&!initialLocal.HasValue&&!initialScale.HasValue&&!mirror&&mode=="none"&&!trackScale)
                    initialRotationWitness=new{initial=new[]{initialWorld.Value.X,initialWorld.Value.Y,initialWorld.Value.Z,initialWorld.Value.W},afterApply=new[]{appliedRotation.X,appliedRotation.Y,appliedRotation.Z,appliedRotation.W},afterUpdate=new[]{Active.Rotation.x,Active.Rotation.y,Active.Rotation.z,Active.Rotation.w}};
                ((IDictionary)trackType.GetField("_properties",Flags)!.GetValue(track)!).Clear();Active.ClearCounts();update.Invoke(null,new[]{parent});
                Check("v2-parent-clearing-resets-start-position",Close(Active.Position,V.Transform(start*.6f,world)));
                Check("v2-parent-clearing-resets-start-rotation",Close(Active.Rotation,world*local));
                Check("v2-parent-clearing-resets-start-scale",Close(Active.Scale,size)&&Active.Positions==1&&Active.Rotations==1&&Active.Scales==1);
                Field(parent,"_track",Activator.CreateInstance(trackType,true));Active.ClearCounts();update.Invoke(null,new[]{parent});
                Check("v2-parent-empty-track-keeps-start-reset",Close(Active.Position,V.Transform(start*.6f,world))&&Close(Active.Rotation,world*local)&&Close(Active.Scale,size)
                    &&Active.Positions==1&&Active.Rotations==1&&Active.Scales==1);
            }
            foreach(bool mirror in new[]{false,true})foreach(V start in new[]{V.Zero,new V(-2,1,3)})foreach(Q startRotation in new[]{Q.Identity,Q.CreateFromAxisAngle(V.UnitZ,.25f)})
            foreach(V offset in new[]{V.Zero,new V(3,-4,7)})foreach(Q world in new[]{Q.Identity,Q.CreateFromAxisAngle(V.UnitY,.35f)})
            foreach(Q local in new[]{Q.Identity,Q.CreateFromAxisAngle(V.UnitX,.45f)})foreach(V size in new[]{V.One,new V(2,.5f,3)})
            foreach(V point in new[]{new V(-1,2,5),new V(2,.5f,1)})
            {
                jointCases++;
                var track=Activator.CreateInstance(trackType,true)!;
                Property(track,"offsetPosition",Native(offset));Property(track,"offsetWorldRotation",Native(world));Property(track,"localRotation",Native(local));Property(track,"scale",Native(size));
                var parent=RuntimeHelpers.GetUninitializedObject(parentType);construct.Invoke(null,new[]{parent});Field(parent,"_track",track);Field(parent,"_leftHanded",mirror);
                var parentPose=new State();active=parentPose;update.Invoke(null,new[]{parent});
                var player=RuntimeHelpers.GetUninitializedObject(playerType);Field(player,"_track",track);Field(player,"_v2",true);Field(player,"_leftHanded",mirror);
                Field(player,"_startPos",Native(start));Field(player,"_startLocalRot",Native(startRotation));
                var playerPose=new State();active=playerPose;playerUpdate.Invoke(null,new[]{player});
                Check("joint-player-parent-local-write-contract",parentPose.Positions==1&&parentPose.Rotations==1&&parentPose.Scales==1&&playerPose.Positions==1&&playerPose.Rotations==1&&playerPose.Scales==0);
                V n=Mirror(point,mirror);Q l=Mirror(local,mirror);
                // Algebra premise: both recorded locals share one identity frame,
                // and the sample point is a child of the recorded parent TRS.
                var pointInFrame=Managed(parentPose.Position)+V.Transform(Managed(parentPose.Scale)*n,Managed(parentPose.Rotation));
                var relative=V.Transform(pointInFrame-Managed(playerPose.Position),Q.Inverse(Managed(playerPose.Rotation)));
                var expected=V.Transform(V.Transform(size*n,l)-start,Q.Inverse(startRotation*l));
                Check("joint-relative-point-independent-composition",V.Distance(relative,expected)<1e-5f);
                var baseline=V.Transform(n-start,Q.Inverse(startRotation));
                if(start==V.Zero&&startRotation==Q.Identity&&size==V.One)
                {identityCancellation++;Check("joint-identity-start-unit-scale-cancels-common-motion",V.Distance(relative,n)<1e-5f);}
                string? kind=start==V.Zero&&startRotation==Q.Identity&&size!=V.One?"scale":
                    start!=V.Zero&&startRotation==Q.Identity&&size==V.One&&local!=Q.Identity?"room-start":
                    start==V.Zero&&startRotation!=Q.Identity&&size==V.One&&local!=Q.Identity?"room-rotation":null;
                if(kind!=null)
                {
                    Check("joint-start-or-scale-invalidates-naive-cancellation",V.Distance(relative,baseline)>.01f);
                    counterexampleKinds[kind]=counterexampleKinds.GetValueOrDefault(kind)+1;
                    if(counterexampleKinds[kind]<=4)counterexamples.Add(new{kind,mirror,start=new[]{start.X,start.Y,start.Z},startRotation=new[]{startRotation.X,startRotation.Y,startRotation.Z,startRotation.W},scale=new[]{size.X,size.Y,size.Z},localRotation=new[]{local.X,local.Y,local.Z,local.W},
                        baseline=new[]{baseline.X,baseline.Y,baseline.Z},relative=new[]{relative.X,relative.Y,relative.Z}});
                }
            }
            return new{schemaVersion=1,cases,failed,scenarios,jointCases,identityCancellation,failures,constructorAdapters,initialRotationWitness,counterexamples,counterexampleKinds,gameStarted=false,menuAdmissionChanged=false,
                scope="full installed ParentObject constructor (MonoBehaviour base constructor skipped), ApplyV2Transform, ParentObject.Update and single-player v2 PlayerTrack.Update with native track properties/vector/quaternion math; stateful local Transform endpoints versus independent System.Numerics composition; controlled post-parent input pose/parsed fields and shared-track algebra under explicit common identity-frame premise; no real note controller, metadata Euler parsing, Init/SetParent/worldPositionStays, Unity hierarchy/world pose, frame scheduling or support admission"};
        }
        finally{active=null;}
    }
}
