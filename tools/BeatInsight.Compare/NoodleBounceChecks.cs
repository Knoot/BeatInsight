using System.Reflection;
using System.Runtime.Loader;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class NoodleBounceChecks
{
    public static object Run(string gameRoot,string family="Bounce")
    {
        if(family is not ("Bounce" or "Circ" or "Cubic"))throw new ArgumentOutOfRangeException(nameof(family));
        string path=Path.Combine(gameRoot,"Plugins/Heck.dll");
        if(Comparison.HashFile(path) is not ("9E5163F09E122713543FB69F89799D1121FB712820E6B4350F7A30C5D790793C" or "B34D376D364D0F94ED4B53147C9DEDE1E4A9FE77880EA76B2EB0BA72B2A91DE4"))
            throw new InvalidDataException("Reinspect changed bounce easing provider");
        var profile=Comparison.HashFile(path)=="B34D376D364D0F94ED4B53147C9DEDE1E4A9FE77880EA76B2EB0BA72B2A91DE4"?NoodleEasingProfile.Normalized:NoodleEasingProfile.Classic;
        var heck=AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        var easing=heck.GetType("Heck.Animation.Easings",true)!;
        var times=Enumerable.Range(0,10001).Select(i=>i/10000f).ToList();
        foreach(float boundary in new[]{0f,float.Epsilon,1e-8f,1e-7f,4f/11,.5f,8f/11,.9f,1f})
            foreach(float transformed in new[]{boundary,1-boundary,boundary*.5f,(1+boundary)*.5f,(1-boundary)*.5f})
                foreach(float time in new[]{MathF.BitDecrement(transformed),transformed,MathF.BitIncrement(transformed)})
                    if(time>=0&&time<=1)times.Add(time);
        int cases=0,failed=0;float maxError=0;
        var failures=new List<object>();
        foreach(string mode in new[]{"In","Out","InOut"})
        {
            var method=easing.GetMethod("Ease"+mode+family,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)!;
            NoodleVectorCurve.TryRead(new JArray(new JArray(0,0,0,0),new JArray(1,0,0,1,"ease"+mode+family)),out var curve);
            foreach(float time in times)
            {
                float actual=(float)method.Invoke(null,new object[]{time})!,own=curve!.At(time,profile).X;
                float error=Math.Abs(actual-own);maxError=Math.Max(maxError,error);cases++;
                bool exact=family=="Cubic"&&mode=="InOut"&&profile==NoodleEasingProfile.Normalized;
                if(!float.IsFinite(error)||error>2e-6f||exact&&actual!=own){failed++;if(failures.Count<20)failures.Add(new{mode,time,actual,own,error,exact});}
            }
        }
        return new{schemaVersion=1,family,profile=profile.ToString(),profileVersion=BeatInsight.Formats.LocalMap.AnalysisProfileVersion,cases,failed,maxError,failures,gameStarted=false,referenceUsed=false,
            scope="actual pinned scalar easing methods against own curve evaluation, dense grid and adjacent floats at transformed branch boundaries; vector/scalar consumers verified separately"};
    }
}
