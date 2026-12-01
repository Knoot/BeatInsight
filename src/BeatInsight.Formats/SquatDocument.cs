using System.Globalization;
using System.IO;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Wall consumers read only these root fields. Stream them without copying
// notes or cloning a potentially large wall metadata subtree.
internal static class SquatDocument
{
    internal static string Create(JObject root,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var text=new StringWriter(CultureInfo.InvariantCulture);
        using var writer=new JsonTextWriter(text);
        writer.WriteStartObject();
        foreach(string key in new[]{"_version","version","_obstacles","obstacles","obstaclesData"})
        {
            token.ThrowIfCancellationRequested();
            var property=root.Property(key);if(property==null)continue;
            writer.WritePropertyName(key);
            WriteValue(writer,property.Value,token);
        }
        writer.WriteEndObject();writer.Flush();
        token.ThrowIfCancellationRequested();return text.ToString();
    }
    internal static void WriteValue(JsonWriter writer,JToken value,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var reader=new JTokenReader(value);
        while(reader.Read())
        {token.ThrowIfCancellationRequested();writer.WriteToken(reader,false);}
        token.ThrowIfCancellationRequested();
    }
}
