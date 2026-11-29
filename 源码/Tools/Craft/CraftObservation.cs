using ShiKe.Services;

namespace ShiKe.Tools.Craft;

internal enum CraftObservationOutcome { Accepted, Unchanged, Failed }

internal enum CraftWindowStopTrigger { ObservationBudget, RejectionLimit, LegalUnchanged, IncompatibleItem, ForegroundLost, Cancelled, InputFailed }

internal enum CraftStallStopTrigger
{
    TransitionAccepted, ExistingMatch, ObservationFailed, StallLimit, RecheckFailed, ForegroundLost, Cancelled, InputFailed,
}

internal readonly record struct CraftObservationWindow(int Attempts, int Same, int Empty, int Different,
    CraftWindowStopTrigger StopTrigger, long ElapsedMs, int BudgetMs, int RejectionLimit);

internal readonly record struct CraftObservation(CraftObservationOutcome Outcome, CraftItemSnapshot? Item,
    CraftObservationWindow Window = default, string? Reason = null, CraftItemSnapshot? RejectedItem = null,
    CraftTransitionCheck? TransitionFailure = null, InputSimulationException? InputError = null)
{
    internal bool CanCaptureDiagnostic => Window.Same > 0 && Window.Different == 0;

    internal static CraftObservation Accepted(CraftItemSnapshot item) => new(CraftObservationOutcome.Accepted, item);
}
