using Newtonsoft.Json;

namespace BeatInsight.Compare;

// Report-only observations. These never change analysis status or loader policy.
// Matching boundary reads are evidence, not an immutable loader input snapshot.
static class SourceContextObservation
{
    internal static string? InfoDigest(string folder)
    {
        try { return Comparison.Hash(Formats.LocalMap.Info(folder).ToString(Formatting.None)); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        { return null; }
    }

    internal static object Complete(string? before,string? after)
        =>new {schemaVersion=1,infoBeforeSha256=before,infoAfterSha256=after,
            infoObservation=before==null||after==null?"unavailable":before==after?"unchanged":"changed",
            digestPolicy="SHA256 of parsed Info JSON serialized with Formatting.None; property order retained",
            scope="Boundary observations around full/menu analysis; not an immutable loader snapshot or proof against intervening file changes"};
}
