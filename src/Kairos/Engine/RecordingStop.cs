namespace Kairos.Engine;

/// <summary>When a record press is a double fire, and when a stop that has not closed its file must be forced.</summary>
public static class RecordingStop
{
    public static bool IsDoubleFire(DateTime startedUtc, DateTime nowUtc) => nowUtc - startedUtc < TimeSpan.FromSeconds(1);

    /// <summary>A stop was asked and the file has not closed: a further press must not ask again (it would restart the 10 s).</summary>
    public static bool IsStopping(DateTime? stopAskedUtc) => stopAskedUtc != null;

    public static bool MustForce(DateTime? stopAskedUtc, DateTime nowUtc, bool stillRecording) =>
        stillRecording && stopAskedUtc is { } asked && nowUtc - asked >= TimeSpan.FromSeconds(10);
}
