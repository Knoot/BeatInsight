using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BeatInsight.Formats;

public static class BeatmapFingerprint
{
    // Hash decoded JSON identically in the menu and in the loaded game data.
    public static string Compute(string json)=>Compute(json,CancellationToken.None);

    internal static string Compute(string json,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(json))throw new ArgumentException("Beatmap JSON is empty",nameof(json));
        return ComputeText(json,token);
    }

    internal static string ComputeText(string json,CancellationToken token)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var encoder=Encoding.UTF8.GetEncoder();
        Span<byte> buffer=stackalloc byte[4096];
        ReadOnlySpan<char> remaining=json.AsSpan();
        bool complete;
        do
        {
            token.ThrowIfCancellationRequested();
            encoder.Convert(remaining,buffer,flush:true,out int charsUsed,out int bytesUsed,out complete);
            hash.AppendData(buffer.Slice(0,bytesUsed));
            remaining=remaining.Slice(charsUsed);
        } while(!complete);
        return BitConverter.ToString(hash.GetHashAndReset()).Replace("-","");
    }
}

// Scoped to one level/attempt series, not a global cache by path or levelId.
public sealed class AttemptFingerprint
{
    public string MapKey {get;}
    public string? Hash {get;private set;}
    WeakReference<object>? source;
    public AttemptFingerprint(string mapKey)=>MapKey=mapKey;
    public void Invalidate(){source=null;Hash=null;}
    public bool Prepare(string mapKey,object loadedSource,Func<string> readJson)
    {
        if(mapKey!=MapKey)return false;
        if(loadedSource==null)throw new ArgumentNullException(nameof(loadedSource));
        if(source!=null&&source.TryGetTarget(out var cached)&&ReferenceEquals(cached,loadedSource)&&Hash!=null)return true;
        // A changed source or a failed read must never reuse the old hash.
        Invalidate();
        string hash=BeatmapFingerprint.Compute(readJson());
        source=new WeakReference<object>(loadedSource);Hash=hash;return true;
    }
}
