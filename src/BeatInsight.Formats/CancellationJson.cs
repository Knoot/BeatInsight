using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

internal static class CancellationJson
{
    internal static JObject Parse(string json,CancellationToken token)
        =>BeatInsight.Internal.CancellationJson.Parse(json,token);
    internal static JObject Read(TextReader source,CancellationToken token)
        =>BeatInsight.Internal.CancellationJson.Read(source,token);
}
