namespace WhaleDeck.Domain.Entities;

public sealed class WorkspacePipelineIntent
{
    public Guid Id { get; init; }
    public Guid WorkspaceId { get; init; }
    public bool IsolatedParallel { get; init; }
    public required string WorkspaceJson { get; init; }
    public required string LoginBinding { get; init; }
    public DateTimeOffset AvailableAtUtc { get; set; }
    public DateTimeOffset? FinishedAtUtc { get; set; }
}

public sealed class WorkspacePipelineStep
{
    public Guid PipelineId { get; init; }
    public required string Key { get; init; }
    public int Position { get; init; }
    public required string Runtime { get; init; }
    public required string Task { get; init; }
    public required string[] DependsOn { get; init; }
    public required string FeaturesJson { get; init; }
    public Guid? RunId { get; set; }
    public string? SkipReason { get; set; }
    public DateTimeOffset? SkippedAtUtc { get; set; }
}
