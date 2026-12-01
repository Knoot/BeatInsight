using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;

namespace BeatInsight.Compare;

// Actual installed binding/event code with explicit host substitutes for Unity endpoints.
static class NoodleParentBindingChecks
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static Session? active;
    static Action<GameObject>? removedHandler;
    static Session Active=>active??throw new InvalidOperationException("No parent binding host");
    static GameObject ComponentObject(object component)=>Active.Components[component];
    static Transform ComponentTransform(object component)=>Active.Transforms[ComponentObject(component)];
    static Transform ObjectTransform(GameObject go)=>Active.Transforms[go];
    static bool ObjectEquality(UnityEngine.Object? a,UnityEngine.Object? b)=>ReferenceEquals(a,b);
    static void SetParent(Transform child,Transform? parent,bool stays)=>Active.Writes.Add((child,parent,stays));
    static void Added(object owner,GameObject go)=>Active.Invoke("OnTrackGameObjectAdded",owner,go);
    static void Removed(GameObject go)=>Active.Invoke("OnTrackGameObjectRemoved",go);
    static void ParentToObject(object owner,Transform child)=>Active.Invoke("ParentToObject",owner,child);
    static void AddGameObject(object track,GameObject go)=>Active.Invoke("AddGameObject",track,go);
    static void RemoveGameObject(object track,GameObject go)=>Active.Invoke("RemoveGameObject",track,go);
    static object? Controller(GameObject go)=>Active.Controllers.GetValueOrDefault(go);
    static object InstantiateController(object instantiator,GameObject go)
    {
        var controller=RuntimeHelpers.GetUninitializedObject(Active.ControllerType);
        Active.Controllers.Add(go,controller);Active.Components.Add(controller,go);return controller;
    }
    static string ObjectName(UnityEngine.Object go)=>"controlled-parent-object";
    static bool ObjectInequality(UnityEngine.Object? a,UnityEngine.Object? b)=>!ReferenceEquals(a,b);
    static void LogError(object logger,object message)=>Active.FactoryLogs.Add(message.ToString()!);
    static object ReferenceSet<T>() where T:class=>new HashSet<T>(ReferenceEqualityComparer.Instance);

    sealed class Session
    {
        public readonly Dictionary<object,GameObject> Components=new(ReferenceEqualityComparer.Instance);
        public readonly Dictionary<GameObject,Transform> Transforms=new(ReferenceEqualityComparer.Instance);
        public readonly List<(Transform Child,Transform? Parent,bool Stays)> Writes=new();
        public readonly Dictionary<string,DynamicMethod> Methods=new();
        public readonly Dictionary<GameObject,object> Controllers=new(ReferenceEqualityComparer.Instance);
        public readonly List<string> FactoryLogs=new();
        public readonly Type Parent,Track,Data,Metadata,Player,ControllerType,Factory;
        public Session()
        {
            var noodle=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("NoodleExtensions"));
            var heck=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Heck"));
            Parent=noodle.GetType("NoodleExtensions.Animation.ParentObject",true)!;
            Track=heck.GetType("Heck.Animation.Track",true)!;
            Player=noodle.GetType("NoodleExtensions.Animation.PlayerTrack",true)!;
            ControllerType=heck.GetType("Heck.Animation.Transform.TransformController",true)!;
            Factory=heck.GetType("Heck.Animation.Transform.TransformControllerFactory",true)!;
            Data=noodle.GetType("NoodleExtensions.NoodleParentTrackEventData",true)!;
            Metadata=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("CustomJSONData"))
                .GetType("CustomJSONData.CustomBeatmap.CustomData",true)!;
            var identity=typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!;
            foreach(var pair in new[]{(Parent,"Init"),(Parent,"OnDestroy"),(Parent,"OnTrackGameObjectAdded"),
                (Parent,"OnTrackGameObjectRemoved"),(Parent,"ParentToObject"),(Track,"AddGameObject"),(Track,"RemoveGameObject")})
            {
                var method=pair.Item1.GetMethod(pair.Item2,Flags)!;
                Methods.Add(pair.Item2,InstalledTranspilerCompiler.Compile(method,identity,Rewrite,exceptionBlocks:true).Method);
            }
            DynamicMethod Adapter(string name,Type[] parameters)
            {
                var method=new DynamicMethod("Controlled"+name,ControllerType,parameters,typeof(NoodleParentBindingChecks).Module,true);
                var il=method.GetILGenerator();for(int i=0;i<parameters.Length;i++)il.Emit(OpCodes.Ldarg,i);
                il.Emit(OpCodes.Call,typeof(NoodleParentBindingChecks).GetMethod(name,Flags)!);
                il.Emit(OpCodes.Castclass,ControllerType);il.Emit(OpCodes.Ret);return method;
            }
            Methods.Add("GetController",Adapter(nameof(Controller),new[]{typeof(GameObject)}));
            Methods.Add("InstantiateController",Adapter(nameof(InstantiateController),new[]{typeof(object),typeof(GameObject)}));
            var create=Factory.GetMethods(Flags).Where(m=>m.Name=="Create").ToArray();
            Methods.Add("FactoryList",InstalledTranspilerCompiler.Compile(create.Single(m=>m.GetParameters()[1].ParameterType.IsGenericType),identity,Rewrite).Method);
            Methods.Add("FactoryOne",InstalledTranspilerCompiler.Compile(create.Single(m=>!m.GetParameters()[1].ParameterType.IsGenericType),identity,Rewrite).Method);
            Methods.Add("AssignTrack",InstalledTranspilerCompiler.Compile(Player.GetMethod("AssignTrack",Flags)!,identity,Rewrite).Method);
        }
        (OpCode,object?) Rewrite(OpCode code,object? operand)
        {
            MethodInfo Adapter(string name)=>typeof(NoodleParentBindingChecks).GetMethod(name,Flags)!;
            if(operand is FieldInfo field&&field.Name=="<0>__OnTrackGameObjectRemoved")
                return(code,typeof(NoodleParentBindingChecks).GetField(nameof(removedHandler),Flags)!);
            if(operand is not MethodInfo m)return(code,operand);
            if(m.DeclaringType==Factory&&m.Name=="Create")
                return(OpCodes.Call,Methods[m.GetParameters()[1].ParameterType.IsGenericType?"FactoryList":"FactoryOne"]);
            if(m.DeclaringType==typeof(GameObject)&&m.Name=="GetComponent"&&m.GetGenericArguments().Single()==ControllerType)
                return(OpCodes.Call,Methods["GetController"]);
            if(m.DeclaringType!.FullName=="Zenject.IInstantiator"&&m.Name=="InstantiateComponent"&&m.GetGenericArguments().Single()==ControllerType)
                return(OpCodes.Call,Methods["InstantiateController"]);
            string? replacement=(m.DeclaringType!.FullName,m.Name) switch
            {
                ("UnityEngine.Component","get_gameObject")=>nameof(ComponentObject),
                ("UnityEngine.Component","get_transform")=>nameof(ComponentTransform),
                ("UnityEngine.GameObject","get_transform")=>nameof(ObjectTransform),
                ("UnityEngine.Object","op_Equality")=>nameof(ObjectEquality),
                ("UnityEngine.Object","op_Inequality")=>nameof(ObjectInequality),
                ("UnityEngine.Object","get_name")=>nameof(ObjectName),
                ("SiraUtil.Logging.SiraLog","Error")=>nameof(LogError),
                ("UnityEngine.Transform","SetParent")=>nameof(SetParent),
                ("NoodleExtensions.Animation.ParentObject","OnTrackGameObjectAdded")=>nameof(Added),
                ("NoodleExtensions.Animation.ParentObject","OnTrackGameObjectRemoved")=>nameof(Removed),
                ("NoodleExtensions.Animation.ParentObject","ParentToObject")=>nameof(ParentToObject),
                ("Heck.Animation.Track","AddGameObject")=>nameof(AddGameObject),
                ("Heck.Animation.Track","RemoveGameObject")=>nameof(RemoveGameObject),
                _=>null
            };
            if(replacement!=null)return(code==OpCodes.Ldftn?code:OpCodes.Call,Adapter(replacement));
            if(m.DeclaringType.Namespace=="UnityEngine")throw new InvalidDataException("Unsubstituted Unity binding endpoint: "+m.Name);
            return(code,operand);
        }
        public void Invoke(string method,params object?[] arguments)=>Methods[method].Invoke(null,arguments);
        public GameObject Object()
        {
            var go=(GameObject)RuntimeHelpers.GetUninitializedObject(typeof(GameObject));
            Transforms.Add(go,(Transform)RuntimeHelpers.GetUninitializedObject(typeof(Transform)));return go;
        }
        public object NewTrack()
        {
            var track=Activator.CreateInstance(Track,true)!;
            Track.GetField("<GameObjects>k__BackingField",Flags)!.SetValue(track,new HashSet<GameObject>(ReferenceEqualityComparer.Instance));
            return track;
        }
        public object NewParent()
        {
            var parent=RuntimeHelpers.GetUninitializedObject(Parent);
            Parent.GetField("<ChildrenTracks>k__BackingField",Flags)!.SetValue(parent,Set(Track));
            Components.Add(parent,Object());return parent;
        }
        public object NewPlayer(bool v2,object factory)
        {
            var player=RuntimeHelpers.GetUninitializedObject(Player);Components.Add(player,Object());
            Player.GetField("_v2",Flags)!.SetValue(player,v2);
            Player.GetField("_transformFactory",Flags)!.SetValue(player,factory);return player;
        }
        public object NewFactory()
        {
            var factory=RuntimeHelpers.GetUninitializedObject(Factory);
            Factory.GetField("_transformControllers",Flags)!.SetValue(factory,Set(ControllerType));return factory;
        }
        public object Set(Type type)=>typeof(NoodleParentBindingChecks).GetMethod(nameof(ReferenceSet),Flags)!.MakeGenericMethod(type).Invoke(null,null)!;
        public object Event(object parent,object child,bool? stays,int major=3)=>Event(parent,new[]{child},stays,major);
        public object Event(object parent,object[] children,bool? stays,int major=3)
        {
            var ctor=Data.GetConstructors(Flags).Single();
            var tracks=(IDictionary)Activator.CreateInstance(ctor.GetParameters()[1].ParameterType)!;
            tracks["parent"]=parent;var names=new List<object>();
            for(int i=0;i<children.Length;i++){string name="child"+i;names.Add(name);tracks[name]=children[i];}
            var custom=(IDictionary)Activator.CreateInstance(Metadata)!;string prefix=major==2?"_":"";
            custom[prefix+"parentTrack"]="parent";custom[prefix+"childrenTracks"]=names;
            if(stays.HasValue)custom[prefix+"worldPositionStays"]=stays.Value;
            return ctor.Invoke(new object[]{custom,tracks,major==2});
        }
        public int Subscribers(object track,string name)=>((Delegate?)Track.GetField(name,Flags)!.GetValue(track))?.GetInvocationList().Length??0;
        public bool HasChild(object parent,object track)
        {
            var set=Parent.GetProperty("ChildrenTracks",Flags)!.GetValue(parent)!;
            return (bool)set.GetType().GetMethod("Contains")!.Invoke(set,new[]{track})!;
        }
        public bool ContainsObject(object track,GameObject go)=>((HashSet<GameObject>)Track.GetProperty("GameObjects",Flags)!.GetValue(track)!).Contains(go);
    }

    internal sealed record TimelineStep(float Time,int SourceIndex,string Kind,object Data);
    internal sealed record TimelineObject(float Time,object[] Tracks);
    internal static object AuditTimeline(IDictionary registry,IEnumerable<TimelineStep> input,bool v2,IEnumerable<TimelineObject>? objectQueries=null)
    {
        if(active!=null)throw new InvalidOperationException("Parent timeline host is not reentrant");
        var host=new Session();var originals=new Dictionary<object,object>(ReferenceEqualityComparer.Instance);
        var names=registry.Keys.Cast<object>().ToDictionary(k=>registry[k]!,k=>k.ToString()!,ReferenceEqualityComparer.Instance);
        var ordered=input.OrderBy(e=>e.Time).ThenBy(e=>e.SourceIndex).ToArray();
        var parents=new List<(object Owner,object Track)>();var expected=new Dictionary<object,object>(ReferenceEqualityComparer.Instance);
        object? actor=null;var player=host.NewPlayer(v2,host.NewFactory());var parentSet=host.Set(host.Parent);
        int cases=0,failed=0,reparents=0;var failures=new List<object>();var states=new List<object>();
        void Check(string name,bool pass,int sourceIndex){cases++;if(!pass&&failures.Count<16)failures.Add(new{name,sourceIndex});if(!pass)failed++;}
        var queries=(objectQueries??Array.Empty<TimelineObject>()).OrderBy(q=>q.Time).ToArray();int cursor=0,multiTrack=0,parented=0,competingParents=0,detachWithRemainingMembership=0;
        var objectSamples=new List<object>();var competingSamples=new List<object>();var detachedSamples=new List<object>();
        void ProbeObjects(float until,bool inclusive)
        {
            while(cursor<queries.Length&&(queries[cursor].Time<until||inclusive&&queries[cursor].Time==until))
            {
                var query=queries[cursor++];var go=host.Object();var transform=host.Transforms[go];
                var owned=query.Tracks.Where(expected.ContainsKey).Select(t=>expected[t]).ToArray();
                int before=host.Writes.Count;foreach(var track in query.Tracks)host.Invoke("AddGameObject",track,go);
                var writes=host.Writes.Skip(before).Where(w=>ReferenceEquals(w.Child,transform)).ToArray();
                Check("note-track-add-parent-request-count",writes.Length==owned.Length,-1);
                Check("note-track-order-last-owned-parent-request",owned.Length==0?writes.Length==0:writes.Length>0&&ReferenceEquals(writes[^1].Parent,host.Transforms[host.Components[owned[^1]]]),-1);
                bool stays=true;for(int i=0;i<Math.Min(writes.Length,owned.Length);i++)stays&=writes[i].Stays==(bool)host.Parent.GetField("_worldPositionStays",Flags)!.GetValue(owned[i])!;
                Check("note-track-add-event-world-position-stays",stays,-1);
                if(query.Tracks.Length>1)multiTrack++;if(owned.Length>0)parented++;
                if(owned.Distinct(ReferenceEqualityComparer.Instance).Count()>1)competingParents++;
                bool detachedWithMembership=false;
                foreach(var track in query.Tracks)
                {
                    int start=host.Writes.Count;host.Invoke("RemoveGameObject",track,go);
                    bool otherMembership=query.Tracks.Any(t=>host.ContainsObject(t,go));
                    var removes=host.Writes.Skip(start).Where(w=>ReferenceEquals(w.Child,transform)).ToArray();
                    Check("note-track-remove-parent-request",expected.ContainsKey(track)?removes.Length==1&&removes[0].Parent is null&&!removes[0].Stays:removes.Length==0,-1);
                    if(otherMembership&&removes.Length>0)detachedWithMembership=true;
                }
                Check("note-track-probe-memberships-released",query.Tracks.All(t=>!host.ContainsObject(t,go)),-1);
                if(detachedWithMembership)detachWithRemainingMembership++;
                var sample=new{query.Time,tracks=query.Tracks.Select(t=>names[t]).ToArray(),
                    parentRequestCount=writes.Length,parentTrackRequests=owned.Select(o=>names[parents.Single(p=>ReferenceEquals(p.Owner,o)).Track]).ToArray(),
                    requestedParentTrack=owned.Length==0?null:names[parents.Single(p=>ReferenceEquals(p.Owner,owned[^1])).Track],detachedWithMembership};
                if(query.Tracks.Length>1&&objectSamples.Count<16)objectSamples.Add(sample);
                if(owned.Distinct(ReferenceEqualityComparer.Instance).Count()>1&&competingSamples.Count<8)competingSamples.Add(sample);
                if(detachedWithMembership&&detachedSamples.Count<8)detachedSamples.Add(sample);
            }
        }
        active=host;removedHandler=null;
        try
        {
            foreach(var track in names.Keys)
            {
                var field=host.Track.GetField("<GameObjects>k__BackingField",Flags)!;var set=field.GetValue(track)!;
                if(((IEnumerable)set).Cast<object>().Any()||host.Subscribers(track,"GameObjectAdded")!=0||host.Subscribers(track,"GameObjectRemoved")!=0)
                    throw new InvalidDataException("Parent timeline requires fresh registry tracks");
                originals.Add(track,set);field.SetValue(track,new HashSet<GameObject>(ReferenceEqualityComparer.Instance));
            }
            foreach(var step in ordered)
            {
                ProbeObjects(step.Time,false);
                if(step.Kind=="AssignPlayerToTrack")
                {
                    actor=step.Data.GetType().GetProperty("Track",Flags)!.GetValue(step.Data)!;
                    host.Invoke("AssignTrack",player,actor);
                    Check("player-registration-matches-current-assignment",names.Keys.All(t=>host.ContainsObject(t,host.Components[player])==ReferenceEquals(t,actor)),step.SourceIndex);
                }
                else if(step.Kind=="AssignTrackParent")
                {
                    var parent=host.NewParent();var track=step.Data.GetType().GetProperty("ParentTrack",Flags)!.GetValue(step.Data)!;
                    var children=((IEnumerable)step.Data.GetType().GetProperty("ChildrenTracks",Flags)!.GetValue(step.Data)!).Cast<object>().ToArray();
                    foreach(var child in children){if(expected.ContainsKey(child))reparents++;expected[child]=parent;}
                    parents.Add((parent,track));host.Invoke("Init",parent,step.Data,false,parentSet);
                    Check("new-parent-object-registers-on-own-track",host.ContainsObject(track,host.Components[parent]),step.SourceIndex);
                }
                else throw new InvalidDataException("Unexpected timeline event");
                var actual=new Dictionary<object,object>(ReferenceEqualityComparer.Instance);bool unique=true;
                foreach(var parent in parents)
                    foreach(var child in ((IEnumerable)host.Parent.GetProperty("ChildrenTracks",Flags)!.GetValue(parent.Owner)!).Cast<object>())
                        unique&=actual.TryAdd(child,parent.Owner);
                Check("native-active-child-ownership-matches-last-assignment",unique&&actual.Count==expected.Count&&expected.All(e=>actual.TryGetValue(e.Key,out var owner)&&ReferenceEquals(owner,e.Value)),step.SourceIndex);
                Check("native-active-child-subscriptions-are-unique",names.Keys.All(t=>host.Subscribers(t,"GameObjectAdded")== (actual.ContainsKey(t)?1:0)&&host.Subscribers(t,"GameObjectRemoved")== (actual.ContainsKey(t)?1:0)),step.SourceIndex);
                var reachable=new HashSet<object>(ReferenceEqualityComparer.Instance);if(actor!=null)reachable.Add(actor);
                bool changed;do{changed=false;foreach(var edge in actual)
                {
                    var parent=parents.Single(p=>ReferenceEquals(p.Owner,edge.Value));
                    if(reachable.Contains(parent.Track))changed|=reachable.Add(edge.Key);
                }}while(changed);
                states.Add(new{step.Time,step.SourceIndex,step.Kind,actor=actor==null?null:names[actor],activeChildTracks=actual.Count,
                    reachableTracks=reachable.Select(t=>names[t]).Order(StringComparer.Ordinal).ToArray(),
                    activeEdges=actual.Select(e=>new{child=names[e.Key],parent=names[parents.Single(p=>ReferenceEquals(p.Owner,e.Value)).Track]}).OrderBy(e=>e.child,StringComparer.Ordinal).ToArray()});
            }
            ProbeObjects(float.PositiveInfinity,true);
        }
        finally
        {
            try
            {
                foreach(var parent in parents)host.Invoke("OnDestroy",parent.Owner);
                Check("all-timeline-parent-subscriptions-released",originals.Keys.All(t=>host.Subscribers(t,"GameObjectAdded")==0&&host.Subscribers(t,"GameObjectRemoved")==0),-1);
            }
            finally
            {
                foreach(var pair in originals)host.Track.GetField("<GameObjects>k__BackingField",Flags)!.SetValue(pair.Key,pair.Value);
                active=null;removedHandler=null;
            }
        }
        return new{cases,failed,events=ordered.Length,parentObjects=parents.Count,reparents,states,failures,
            objectProbes=new{count=cursor,multiTrack,parented,competingParents,detachWithRemainingMembership,samples=objectSamples,competingSamples,detachedSamples,
                scope="fresh host GameObject attached/removed through actual Track Add/Remove in parsed note track order at nominal note time after same-time bindings; SetParent requests recorded, not Unity hierarchy; not actual note spawn/despawn/cut or lifecycle ordering"},
            scope="actual ParentObject.Init and PlayerTrack.AssignTrack on fresh parsed registry identities, source time/index order explicitly invoked by host; independent last-child-owner model versus native ChildrenTracks and subscriptions, cleanup restores registry object sets; structural reachable tracks and controlled Track notifications only, no parent transforms/ApplyV2Transform, Unity parenting/cycle rejection, real callback delivery or pose admission"};
    }

    public static object Run()
    {
        if(active!=null)throw new InvalidOperationException("Parent binding host is not reentrant");
        var host=new Session();active=host;removedHandler=null;
        int cases=0,failed=0,scenarios=0;var failures=new List<object>();
        void Check(string name,bool pass){cases++;if(!pass){failed++;failures.Add(new{name,scenario=scenarios});}}
        try
        {
            foreach(int major in new[]{2,3})foreach(bool mirror in new[]{false,true})foreach(bool? stays in new bool?[]{null,false,true})foreach(int count in new[]{0,1,3})
            {
                scenarios++;host.Writes.Clear();
                var child=host.NewTrack();var firstTrack=host.NewTrack();var secondTrack=host.NewTrack();
                var first=host.NewParent();var second=host.NewParent();var parents=host.Set(host.Parent);
                var existing=Enumerable.Range(0,count).Select(_=>host.Object()).ToArray();
                foreach(var go in existing)host.Invoke("AddGameObject",child,go);
                var data=host.Event(firstTrack,child,stays,major);
                Check("event-world-position-stays-default",(bool)host.Data.GetProperty("WorldPositionStays",Flags)!.GetValue(data)! ==(stays??false));
                host.Invoke("Init",first,data,mirror,parents);
                Check("existing-objects-attached",host.Writes.Count==count&&host.Writes.All(w=>ReferenceEquals(w.Parent,host.Transforms[host.Components[first]])&&w.Stays==(stays??false)));
                Check("parent-registered",host.ContainsObject(firstTrack,host.Components[first]));
                Check("initial-bindings",host.HasChild(first,child)&&host.Subscribers(child,"GameObjectAdded")==1&&host.Subscribers(child,"GameObjectRemoved")==1);
                var fresh=host.Object();int before=host.Writes.Count;
                host.Invoke("AddGameObject",child,fresh);host.Invoke("AddGameObject",child,fresh);
                Check("duplicate-add-notifies-twice",host.Writes.Count==before+2&&host.ContainsObject(child,fresh));
                Check("fresh-object-attached",host.Writes.Skip(before).All(w=>ReferenceEquals(w.Parent,host.Transforms[host.Components[first]])&&w.Stays==(stays??false)));
                host.Invoke("RemoveGameObject",child,fresh);host.Invoke("RemoveGameObject",child,fresh);
                Check("duplicate-remove-notifies-twice",host.Writes.Count==before+4&&!host.ContainsObject(child,fresh));
                Check("removed-object-unparented-with-false",host.Writes.Skip(before+2).All(w=>w.Parent is null&&!w.Stays));
                before=host.Writes.Count;
                host.Invoke("Init",second,host.Event(secondTrack,child,!(stays??false),major),!mirror,parents);
                Check("reparent-existing-objects",host.Writes.Count==before+count&&host.Writes.Skip(before).All(w=>ReferenceEquals(w.Parent,host.Transforms[host.Components[second]])&&w.Stays==!(stays??false)));
                Check("previous-parent-loses-child",!host.HasChild(first,child)&&host.HasChild(second,child));
                Check("reparent-does-not-duplicate-subscriptions",host.Subscribers(child,"GameObjectAdded")==1&&host.Subscribers(child,"GameObjectRemoved")==1);
                host.Invoke("OnDestroy",first);
                Check("old-parent-destroy-keeps-new-subscriptions",host.Subscribers(child,"GameObjectAdded")==1&&host.Subscribers(child,"GameObjectRemoved")==1);
                before=host.Writes.Count;host.Invoke("AddGameObject",child,fresh);
                Check("new-owner-receives-add",host.Writes.Count==before+1&&ReferenceEquals(host.Writes[^1].Parent,host.Transforms[host.Components[second]]));
                before=host.Writes.Count;host.Invoke("OnDestroy",second);
                Check("destroy-unsubscribes-without-transform-write",host.Writes.Count==before&&host.Subscribers(child,"GameObjectAdded")==0&&host.Subscribers(child,"GameObjectRemoved")==0);
                host.Invoke("RemoveGameObject",child,fresh);host.Invoke("AddGameObject",child,fresh);
                Check("destroyed-parent-does-not-receive-events",host.Writes.Count==before);
                Check("destroy-alone-keeps-parent-registration",host.ContainsObject(secondTrack,host.Components[second]));
                var self=host.NewTrack();var rejected=host.NewParent();bool throws=false;
                try{host.Invoke("Init",rejected,host.Event(self,self,stays,major),mirror,parents);}
                catch(TargetInvocationException e) when(e.InnerException is InvalidOperationException){throws=true;}
                Check("self-parent-rejected-atomically",throws&&!host.ContainsObject(self,host.Components[rejected])&&!host.HasChild(rejected,self));
            }
            foreach(bool v2 in new[]{false,true})foreach(bool sameTrack in new[]{false,true})foreach(bool preexisting in new[]{false,true})
            {
                scenarios++;host.FactoryLogs.Clear();
                var factory=host.NewFactory();var player=host.NewPlayer(v2,factory);var go=host.Components[player];
                var first=host.NewTrack();var second=sameTrack?first:host.NewTrack();
                if(preexisting)InstantiateController(null!,go);
                host.Invoke("AssignTrack",player,first);
                Check("player-initial-track-registration",host.ContainsObject(first,go));
                var controller=Controller(go);
                Check("player-v2-skips-controller-creation",v2?preexisting==(controller!=null):controller!=null);
                host.Invoke("AssignTrack",player,second);
                Check("player-reassign-track-identity",host.ContainsObject(second,go)&&(sameTrack||!host.ContainsObject(first,go)));
                Check("player-controller-reused",ReferenceEquals(Controller(go),controller));
                if(!v2)
                {
                    var tracks=(IList)host.ControllerType.GetProperty("Tracks",Flags)!.GetValue(controller)!;
                    Check("player-overwrite-replaces-tracks",tracks.Count==1&&ReferenceEquals(tracks[0],second));
                    Check("player-stores-controller",ReferenceEquals(host.Player.GetField("_transformController",Flags)!.GetValue(player),controller));
                    var owned=(IEnumerable)host.Factory.GetField("_transformControllers",Flags)!.GetValue(factory)!;
                    Check("factory-owns-only-created-component",owned.Cast<object>().Count()==(preexisting?0:1));
                    Check("overwrite-logs-existing-controller",host.FactoryLogs.Count==(preexisting?2:1));
                    var unchanged=host.NewTrack();
                    host.Invoke("FactoryOne",factory,go,unchanged,false);
                    tracks=(IList)host.ControllerType.GetProperty("Tracks",Flags)!.GetValue(controller)!;
                    Check("parent-no-overwrite-keeps-existing-tracks",tracks.Count==1&&ReferenceEquals(tracks[0],second)&&host.FactoryLogs.Count==(preexisting?3:2));
                }
            }
            foreach(int major in new[]{2,3})foreach(bool stays in new[]{false,true})
            {
                scenarios++;host.Writes.Clear();
                var parentTrack=host.NewTrack();var secondTrack=host.NewTrack();
                var children=Enumerable.Range(0,3).Select(_=>host.NewTrack()).ToArray();
                var parent=host.NewParent();var replacement=host.NewParent();var parents=host.Set(host.Parent);
                var go=host.Object();foreach(var child in children)host.Invoke("AddGameObject",child,go);
                host.Invoke("Init",parent,host.Event(parentTrack,children,stays,major),false,parents);
                Check("three-child-tracks-bind-shared-object-three-times",host.Writes.Count==3&&children.All(child=>host.HasChild(parent,child)&&host.Subscribers(child,"GameObjectAdded")==1&&host.Subscribers(child,"GameObjectRemoved")==1));
                int before=host.Writes.Count;host.Invoke("RemoveGameObject",children[0],go);
                Check("shared-object-removal-detaches-despite-other-membership",host.Writes.Count==before+1&&host.Writes[^1].Parent is null&&!host.Writes[^1].Stays&&host.ContainsObject(children[1],go));
                before=host.Writes.Count;
                host.Invoke("Init",replacement,host.Event(secondTrack,children[1],!stays,major),false,parents);
                Check("subset-reparent-keeps-other-child-tracks",host.Writes.Count==before+1&&host.HasChild(parent,children[0])&&!host.HasChild(parent,children[1])&&host.HasChild(parent,children[2])&&host.HasChild(replacement,children[1]));
                host.Invoke("OnDestroy",parent);
                Check("subset-reparent-destroy-unsubscribes-only-owned-tracks",host.Subscribers(children[0],"GameObjectAdded")==0&&host.Subscribers(children[1],"GameObjectAdded")==1&&host.Subscribers(children[2],"GameObjectAdded")==0);
                before=host.Writes.Count;
                for(int i=0;i<1000;i++){host.Invoke("RemoveGameObject",children[1],go);host.Invoke("AddGameObject",children[1],go);}
                Check("repeated-pool-events-remain-single-subscriber",host.Writes.Count==before+2000&&host.Subscribers(children[1],"GameObjectAdded")==1&&host.Subscribers(children[1],"GameObjectRemoved")==1);
                Check("repeated-pool-events-preserve-owner-and-flags",host.Writes.Skip(before).Where((_,i)=>i%2==0).All(w=>w.Parent is null&&!w.Stays)&&host.Writes.Skip(before).Where((_,i)=>i%2==1).All(w=>ReferenceEquals(w.Parent,host.Transforms[host.Components[replacement]])&&w.Stays==!stays));
                host.Invoke("OnDestroy",replacement);
                Check("final-owner-destroy-removes-all-child-handlers",children.All(child=>host.Subscribers(child,"GameObjectAdded")==0&&host.Subscribers(child,"GameObjectRemoved")==0));
            }
            foreach(int length in new[]{2,3})
            {
                scenarios++;host.Writes.Clear();var parents=host.Set(host.Parent);
                var tracks=Enumerable.Range(0,length).Select(_=>host.NewTrack()).ToArray();
                var owners=Enumerable.Range(0,length).Select(_=>host.NewParent()).ToArray();
                // The recording endpoint deliberately accepts every request. Unity may
                // reject cyclic SetParent; no claim about native acceptance is made.
                for(int i=0;i<length;i++)host.Invoke("Init",owners[i],host.Event(tracks[i],tracks[(i+1)%length],false),false,parents);
                var graph=new Dictionary<Transform,Transform?>(ReferenceEqualityComparer.Instance);
                foreach(var write in host.Writes)graph[write.Child]=write.Parent;
                bool cycle=false;
                foreach(var start in graph.Keys)
                {
                    var seen=new HashSet<Transform>(ReferenceEqualityComparer.Instance);Transform? node=start;
                    while(node is not null&&graph.TryGetValue(node,out var next))
                    {
                        if(!seen.Add(node)){cycle=true;break;}node=next;
                    }
                }
                Check("transitive-cycle-produces-cyclic-parent-requests-in-host",cycle);
                foreach(var owner in owners)host.Invoke("OnDestroy",owner);
                Check("cycle-bindings-still-unsubscribe",tracks.All(t=>host.Subscribers(t,"GameObjectAdded")==0&&host.Subscribers(t,"GameObjectRemoved")==0));
            }
            return new{schemaVersion=1,cases,failed,scenarios,failures,gameStarted=false,menuAdmissionChanged=false,
                scope="actual installed ParentObject Init/OnDestroy/added/removed/ParentToObject, PlayerTrack.AssignTrack, TransformControllerFactory.Create overloads and Track Add/Remove IL; actual track events, collections and v2/v3 event constructors; Unity component access, equality, SetParent, DI component creation and logging replaced with controlled host; host objects use reference comparers instead of Unity identity; no native pose, destroyed-object semantics, full teardown or transitive cycle proof"};
        }
        finally{active=null;removedHandler=null;}
    }
}
