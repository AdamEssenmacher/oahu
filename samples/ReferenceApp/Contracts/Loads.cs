using AdamE.Oahu;

namespace ReferenceApp;

public enum LoadPhase { Idle, Loading, CleaningUp, Cancelled, Loaded }

[OahuContract]
public interface ILoadsViewModel
{
    IOahuState<LoadPhase> Details { get; }
    IOahuState<LoadPhase> Preview { get; }
    Task LoadDetails(CancellationToken cancellation);
    Task LoadPreview(CancellationToken cancellation);
    void FinishDetails();
    void FinishPreview();
}
