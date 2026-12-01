using Mono.Cecil;
using Mono.Cecil.Cil;

namespace BeatInsight.Compare;

// Installed IL contracts only. This does not execute Unity parenting or prove geometry.
static class NoodleParentContractChecks
{
    public static object Run(string gameRoot)
    {
        using var noodle=ModuleDefinition.ReadModule(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"));
        using var heck=ModuleDefinition.ReadModule(Path.Combine(gameRoot,"Plugins/Heck.dll"));
        MethodDefinition Method(ModuleDefinition module,string type,string name,int? parameters=null)=>module.Types
            .Single(t=>t.FullName==type).Methods.Single(m=>m.Name==name&&(!parameters.HasValue||m.Parameters.Count==parameters));
        const string parent="NoodleExtensions.Animation.ParentObject",track="Heck.Animation.Track";
        const string factory="Heck.Animation.Transform.TransformControllerFactory";
        var init=Method(noodle,parent,"Init");
        var destroy=Method(noodle,parent,"OnDestroy");
        var attach=Method(noodle,parent,"ParentToObject");
        var detach=Method(noodle,parent,"OnTrackGameObjectRemoved");
        var callback=Method(noodle,"NoodleExtensions.Animation.AssignTrackParent","Callback");
        var assign=Method(noodle,"NoodleExtensions.Animation.PlayerTrack","AssignTrack");
        // The overload is selected below by parameter type rather than reflection order.
        var create=heck.Types.Single(t=>t.FullName==factory).Methods.Single(m=>m.Name=="Create"&&m.Parameters[1].ParameterType.Name.StartsWith("List`",StringComparison.Ordinal));
        bool Calls(Instruction i,string type,string name)=>i.Operand is MethodReference m&&m.DeclaringType.FullName==type&&m.Name==name;
        Instruction Call(MethodDefinition m,string type,string name)=>m.Body.Instructions.Single(i=>Calls(i,type,name));
        var checks=new List<object>();int failed=0;
        void Check(string name,bool pass){checks.Add(new{name,pass});if(!pass)failed++;}
        bool Has(MethodDefinition m,string type,string name)=>m.Body.Instructions.Any(i=>Calls(i,type,name));
        Check("direct-self-parent-rejected-before-registration",init.Body.Instructions.Single(i=>i.OpCode.Code==Code.Throw).Offset<Call(init,track,"AddGameObject").Offset);
        Check("parent-object-registered-on-parent-track",Has(init,track,"AddGameObject"));
        Check("reparent-removes-old-added-handler",Call(init,track,"remove_GameObjectAdded").Offset<Call(init,track,"add_GameObjectAdded").Offset);
        Check("reparent-removes-old-removed-handler",Call(init,track,"remove_GameObjectRemoved").Offset<Call(init,track,"add_GameObjectRemoved").Offset);
        Check("existing-child-objects-parented-before-subscription",Call(init,parent,"ParentToObject").Offset<Call(init,track,"add_GameObjectAdded").Offset);
        var setParent=Call(attach,"UnityEngine.Transform","SetParent");
        Check("attach-passes-event-world-position-stays",setParent.Previous.Operand is FieldReference f&&f.Name=="_worldPositionStays");
        var removeParent=Call(detach,"UnityEngine.Transform","SetParent");
        Check("remove-resets-to-null-parent-with-false",removeParent.Previous.OpCode.Code==Code.Ldc_I4_0&&removeParent.Previous.Previous.OpCode.Code==Code.Ldnull);
        Check("destroy-unsubscribes-both-events",Has(destroy,track,"remove_GameObjectAdded")&&Has(destroy,track,"remove_GameObjectRemoved"));
        Check("destroy-does-not-detach-or-remove-track-registration",!Has(destroy,"UnityEngine.Transform","SetParent")&&!Has(destroy,track,"RemoveGameObject"));
        Check("player-reassign-removes-old-registration-first",Call(assign,track,"RemoveGameObject").Offset<Call(assign,track,"AddGameObject").Offset);
        Check("player-controller-allows-overwrite",Call(assign,factory,"Create").Previous.OpCode.Code==Code.Ldc_I4_1);
        Check("parent-controller-does-not-overwrite",Call(callback,factory,"Create").Previous.OpCode.Code==Code.Ldc_I4_0);
        Check("parent-v3-disables-legacy-update",Call(callback,"UnityEngine.Behaviour","set_enabled").Previous.OpCode.Code==Code.Ldc_I4_0);
        var apply=Call(callback,"Heck.Animation.Transform.TransformData","Apply");
        Check("parent-v3-applies-initial-transform-before-controller",apply.Offset<Call(callback,factory,"Create").Offset&&((MethodReference)apply.Operand).Parameters.Count==2);
        Check("controller-reuses-existing-component",create.Body.Instructions.Any(i=>i.Operand is GenericInstanceMethod m&&m.Name=="GetComponent"&&m.GenericArguments.Single().Name=="TransformController"));
        Check("controller-overwrite-replaces-tracks",Has(create,"Heck.Animation.Transform.TransformController","set_Tracks"));
        foreach(string name in new[]{"AddGameObject","RemoveGameObject"})
        {
            var m=Method(heck,track,name);
            var mutation=m.Body.Instructions.Single(i=>i.Operand is MethodReference mr&&mr.DeclaringType.Name=="HashSet`1"&&mr.Name==(name=="AddGameObject"?"Add":"Remove"));
            Check(name+"-ignores-set-mutation-result",mutation.Next.OpCode.Code==Code.Pop);
            Check(name+"-still-invokes-notification",m.Body.Instructions.Any(i=>i.Operand is MethodReference mr&&mr.Name=="Invoke"&&i.Offset>mutation.Offset));
        }
        return new{schemaVersion=1,cases=checks.Count,failed,checks,gameStarted=false,menuAdmissionChanged=false,
            scope="installed IL assertions under player-track suite dependency pins; no native Transform operations, parent lifecycle execution, transitive cycle proof or physical geometry validation"};
    }
}
