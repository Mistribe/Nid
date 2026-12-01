using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;

namespace Nid.Host.Jobs;

/// <summary>What <see cref="IDvfJobTrigger"/> is when the host runs without jobs (<c>Jobs:Enabled=false</c>, as in tests).</summary>
public sealed class JobsDisabledDvfTrigger : IDvfJobTrigger
{
    public Task<Result> TriggerAsync(CancellationToken ct)
        => Task.FromResult(Result.Failure(new Failure(DvfCodes.JobsDisabled, "Scheduled jobs are disabled on this instance.", null)));
}
