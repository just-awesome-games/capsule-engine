namespace Capsule.Bench;

// One suite run: the machine and build, then one row of one shape per workload. Lane is "all", or the one lane
// `--lane` named.
internal sealed record SuiteRecord(
    string Timestamp,
    string Label,
    string Lane,
    bool Uncapped,
    string Commit,
    string Configuration,
    bool NativeAot,
    string Os,
    string Cpu,
    string Gpu,
    string EngineVersion,
    IReadOnlyList<WorkloadRecord> Workloads);

// One workload's row. The README's "Reading a record" lists which columns each lane fills.
internal sealed record WorkloadRecord(string Name, string Mode, string Surface)
{
    public int? Steps { get; init; }

    public int? Frames { get; init; }

    public Percentiles? DrawMs { get; init; }

    public Percentiles? UpdateMs { get; init; }

    public StepTiming? StepMs { get; init; }

    public StepTiming? ViewMs { get; init; }

    public long? StepBytes { get; init; }

    public long? ViewBytes { get; init; }

    public long? FrameBytes { get; init; }

    public Percentiles? IntervalMs { get; init; }

    public required int Gen0Collections { get; init; }

    public string? CaptureSha256 { get; init; }

    public Percentiles? RecordedDrawMs { get; init; }

    public long? UploadBytes { get; init; }

    public long? TextureBytes { get; init; }
}

// Milliseconds per fixed step, or per frame built after one, each timed on its own.
internal sealed record StepTiming(double Median, double P95)
{
    internal static StepTiming Of(double[] values)
    {
        Percentiles timing = Percentiles.Of(values);

        return new StepTiming(timing.Median, timing.P95);
    }
}
