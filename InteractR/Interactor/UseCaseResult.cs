using System.Collections.Generic;

namespace InteractR.Interactor;

public class UseCaseResult
{
    public UseCaseResult(bool success, IEnumerable<IUseCaseFailure>? failures = null)
    {
        Success = success;
        Failures = failures ?? [];
    }

    public bool Success { get; }
    public IEnumerable<IUseCaseFailure> Failures { get; }
}