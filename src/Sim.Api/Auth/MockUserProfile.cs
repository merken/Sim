namespace Sim.Api.Auth;

/// <summary>
/// The identity that fake tokens represent.
/// Tests can assert on these claims.
/// </summary>
public class MockUserProfile
{
    public MockUserProfile(
        string objectId,
        string upn,
        string name,
        IReadOnlyList<string> roles,
        IReadOnlyDictionary<string, string> extraClaims)
    {
        ObjectId = objectId;
        Upn = upn;
        Name = name;
        Roles = roles;
        ExtraClaims = extraClaims;
    }

    public string ObjectId { get; }
    public string Upn { get; }
    public string Name { get; }
    public IReadOnlyList<string> Roles { get; }
    public IReadOnlyDictionary<string, string> ExtraClaims { get; }
}
