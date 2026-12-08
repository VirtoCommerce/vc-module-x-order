using Xunit;

namespace VirtoCommerce.XOrder.Tests.Helpers;

/// <summary>
/// Test classes that set the static ClaimsPrincipalExtensions.UserIdClaimTypes. They run in this collection,
/// so they never run in parallel with each other.
/// </summary>
[CollectionDefinition(Name)]
public class UserIdClaimTypesCollection
{
    public const string Name = "UserIdClaimTypes";
}
