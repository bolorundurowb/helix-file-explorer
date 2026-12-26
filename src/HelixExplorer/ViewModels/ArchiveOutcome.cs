namespace HelixExplorer.ViewModels;

public enum ArchiveOutcomeKind
{
    Passed,

    /// <summary>Nothing is known to be wrong, but the check does not support a claim of success.</summary>
    Unconfirmed,

    Failed,
}

public sealed record ArchiveOutcome(ArchiveOutcomeKind Kind, string Title, string Detail)
{
    public bool IsPassed => Kind == ArchiveOutcomeKind.Passed;

    public bool IsUnconfirmed => Kind == ArchiveOutcomeKind.Unconfirmed;

    public bool IsFailed => Kind == ArchiveOutcomeKind.Failed;
}