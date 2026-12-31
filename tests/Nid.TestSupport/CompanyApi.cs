using System.Net;
using System.Text.Json;
using Nid.Core.Contracts;

namespace Nid.TestSupport;

/// <summary>Shared by the SCI tests: bodies and readers of <c>/api/v1/realestate/companies</c>.</summary>
public static class CompanyApi
{
    public const string Companies = "/api/v1/realestate/companies";

    public static Dictionary<string, object?> Partner(PersonId person, int shares, Guid? id = null)
        => new() { ["id"] = id ?? Guid.NewGuid(), ["personId"] = person.Value, ["shares"] = shares };

    public static Dictionary<string, object?> Outside(string name, int shares, Guid? id = null)
        => new() { ["id"] = id ?? Guid.NewGuid(), ["name"] = name, ["shares"] = shares };

    public static Dictionary<string, object?> Owed(Dictionary<string, object?> partner, string amount)
        => new() { ["partnerId"] = partner["id"], ["amount"] = amount };

    public static Dictionary<string, object?> Statement(string asOf, string house = "300000", string loan = "100000", params object[] owed)
        => new() { ["asOf"] = asOf, ["houseValue"] = house, ["loanBalance"] = loan, ["owed"] = owed };

    /// <summary>The SCI spec's example, on 2025-10-01: Alice (adult A) and Bob (adult B) 400 shares each, Paul outside the household 200, Alice owed 10 000 €.</summary>
    public static Dictionary<string, object?> Tilleuls(NidApp app, string visibility = "shared")
    {
        var alice = Partner(app.AdultA, 400);
        return Body(Statement("2025-10-01", owed: Owed(alice, "10000")), visibility, alice, Partner(app.AdultB, 400), Outside("Paul", 200));
    }

    public static Dictionary<string, object?> Body(Dictionary<string, object?> first, string visibility, params Dictionary<string, object?>[] partners)
        => new() { ["name"] = "SCI Les Tilleuls", ["houseLabel"] = "Maison", ["visibility"] = visibility, ["partners"] = partners, ["statement"] = first };

    public static async Task<Guid> NewCompanyAsync(NidApp app, Dictionary<string, object?> body, PersonId? actor = null)
        => await LoanApi.CreatedAsync(await app.RawAsync(actor ?? app.AdultA, HttpMethod.Post, Companies, body));

    public static async Task<JsonElement> CompanyAsync(NidApp app, Guid id, PersonId? actor = null)
    {
        var response = await app.RawAsync(actor ?? app.AdultA, HttpMethod.Get, $"{Companies}/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await LoanApi.JsonAsync(response);
    }
}
