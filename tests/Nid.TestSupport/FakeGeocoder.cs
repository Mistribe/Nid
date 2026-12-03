using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;

namespace Nid.TestSupport;

/// <summary>Answers every address with <see cref="Answer"/>; never touches the network.</summary>
public sealed class FakeGeocoder : IGeocoder
{
    /// <summary>The match served; <c>null</c> means no match (the client answers <c>Maybe.None</c>).</summary>
    public GeocodeMatch? Answer { get; set; }

    /// <summary>When set, every request fails with <see cref="DvfCodes.GeocoderUnavailable"/>.</summary>
    public bool Unavailable { get; set; }

    public List<string> Calls { get; } = [];

    /// <summary>Run while a call is in flight, before it answers: another request racing the geocoder.</summary>
    public Func<Task>? DuringCall { get; set; }

    /// <summary>What every test host uses unless a test installs its own: the geocoder is unavailable.</summary>
    public static FakeGeocoder Offline() => new() { Unavailable = true };

    public async Task<Result<Maybe<GeocodeMatch>>> LocateAsync(string address, CancellationToken ct)
    {
        lock (Calls) Calls.Add(address);
        if (DuringCall is { } during)
            await during();
        return Unavailable
            ? Result.Failure<Maybe<GeocodeMatch>>(new Failure(DvfCodes.GeocoderUnavailable, "Fake geocoder failure.", null))
            : Result.Success(Answer is { } match ? Maybe.Some(match) : Maybe.None<GeocodeMatch>());
    }
}
