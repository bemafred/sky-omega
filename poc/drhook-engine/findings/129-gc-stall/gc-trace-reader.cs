#:package Microsoft.Diagnostics.Tracing.TraceEvent@3.1.30
#:property TargetFramework=net10.0
// Reads a .nettrace of Microsoft-Windows-DotNETRuntime GC events (keyword 0x1, informational), by event id: 9
// GCSuspendEEBegin, 8 GCSuspendEEEnd, 7 GCRestartEEBegin, 3 GCRestartEEEnd, 1 GCStart. A restart between a suspension's
// begin and its end is SuspendEE backing off: it restarted the runtime and tried again.
using System.Globalization;
using Microsoft.Diagnostics.Tracing;

var runtime = new Guid("e13c0d23-ccbc-4e12-931b-d9cc2eee27e4");
foreach (string path in args)
{
    double begin = -1; int restarts = 0;
    var suspensions = new List<(double Ms, int Restarts)>();
    int gcs = 0;
    using var source = new EventPipeEventSource(path);
    source.AllEvents += e =>
    {
        if (e.ProviderGuid != runtime) return;
        switch ((int)e.ID)
        {
            case 1: gcs++; break;
            case 9: begin = e.TimeStampRelativeMSec; restarts = 0; break;
            case 7: if (begin >= 0) restarts++; break;
            case 8: if (begin >= 0) { suspensions.Add((e.TimeStampRelativeMSec - begin, restarts)); begin = -1; } break;
        }
    };
    source.Process();
    Console.WriteLine($"== {Path.GetFileName(path)}: {gcs} collections, {suspensions.Count} suspensions, {suspensions.Count(s => s.Restarts > 0)} of them backed off, {suspensions.Sum(s => s.Restarts)} restarts inside them");
    Console.WriteLine("   longest: " + string.Join("; ", suspensions.OrderByDescending(s => s.Ms).Take(5)
        .Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Ms:F1} ms, {s.Restarts} restarts"))));
}
