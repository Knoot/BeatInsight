using System;
using System.IO;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Internal;

internal static class CancellationJson
{
    internal static JObject Parse(string json,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!token.CanBeCanceled)return JObject.Parse(json);
        using var source=new StringReader(json);
        return Read(source,token);
    }

    internal static JObject Read(TextReader source,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var guarded=new GuardedReader(source,token);
        using var reader=new JsonTextReader(guarded);
        var result=JObject.Load(reader);
        // Match JObject.Parse: consume trailing comments/whitespace and reject
        // extra JSON content instead of silently accepting the first object.
        while(reader.Read()){}
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal static JsonTextReader OpenReader(TextReader source,CancellationToken token)
        =>new JsonTextReader(new GuardedReader(source,token));

    // JsonTextReader fills its buffer through TextReader. Checking each fill
    // also interrupts huge strings/comments that contain no intermediate tokens.
    sealed class GuardedReader : TextReader
    {
        readonly TextReader source;
        readonly CancellationToken token;
        internal GuardedReader(TextReader source,CancellationToken token)
        {this.source=source??throw new ArgumentNullException(nameof(source));this.token=token;}
        public override int Read(char[] buffer,int index,int count)
        {token.ThrowIfCancellationRequested();int read=source.Read(buffer,index,count);token.ThrowIfCancellationRequested();return read;}
        public override int Read(Span<char> buffer)
        {token.ThrowIfCancellationRequested();int read=source.Read(buffer);token.ThrowIfCancellationRequested();return read;}
        public override int Read()
        {token.ThrowIfCancellationRequested();int read=source.Read();token.ThrowIfCancellationRequested();return read;}
        public override int Peek()
        {token.ThrowIfCancellationRequested();return source.Peek();}
    }
}
