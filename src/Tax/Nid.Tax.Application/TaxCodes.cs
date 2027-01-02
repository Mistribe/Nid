using Nid.Core.Contracts;
using Nid.Tax.Contracts;
using Nid.Tax.Domain;
using Nid.Platform.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.Tax.Application;

public static class TaxCodes
{
    public const string InvalidYear = "tax.invalid_year";
    public const string InvalidProfile = "tax.invalid_profile";
    public const string InvalidInputs = "tax.invalid_inputs";

    public const string InvalidWithholding = "tax.invalid_withholding";

    /// <summary>The year's applied withholding rates changed since the client read them. HTTP 409.</summary>
    public const string WithholdingConflict = "tax.withholding_conflict";

    /// <summary>#630: the year's profile changed since the client read it (another adult saved it). HTTP 409.</summary>
    public const string ProfileConflict = "tax.profile_conflict";
}
