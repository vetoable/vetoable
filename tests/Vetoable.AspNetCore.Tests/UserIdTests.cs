using System.Security.Claims;

namespace Vetoable.AspNetCore.Tests;

/// <summary>One person, one id, whichever door they come through (API, MCP, windows, the user directory).</summary>
public class UserIdTests
{
    private static ClaimsPrincipal User(params Claim[] claims) => new ClaimsPrincipal(new ClaimsIdentity(claims, "test", ClaimTypes.Name, ClaimTypes.Role));

    [Fact]
    public void The_sub_claim_wins() =>
        Assert.Equal("s1", VetoableClaims.UserId(User(new("sub", "s1"), new(ClaimTypes.NameIdentifier, "n1"), new(ClaimTypes.Name, "Ann"))));

    [Fact]
    public void Identity_and_cookie_sign_ins_have_the_name_identifier_not_sub_and_the_user_name_is_not_the_id() =>
        Assert.Equal("guid-1", VetoableClaims.UserId(User(new(ClaimTypes.NameIdentifier, "guid-1"), new(ClaimTypes.Name, "ann@example.com"))));

    [Fact]
    public void Only_a_user_name_is_the_id_when_nothing_better_exists() =>
        Assert.Equal("ann", VetoableClaims.UserId(User(new Claim(ClaimTypes.Name, "ann"))));

    [Fact]
    public void A_claim_is_trimmed_and_one_of_white_space_falls_through_to_the_next_source()
    {
        Assert.Equal("s1", VetoableClaims.UserId(User(new("sub", "  s1 "), new(ClaimTypes.NameIdentifier, "n1"))));
        Assert.Equal("n1", VetoableClaims.UserId(User(new("sub", "   "), new(ClaimTypes.NameIdentifier, " n1"), new(ClaimTypes.Name, "Ann"))));
        Assert.Equal("Ann", VetoableClaims.UserId(User(new("sub", ""), new(ClaimTypes.NameIdentifier, "\t "), new(ClaimTypes.Name, "Ann"))));
        Assert.Null(VetoableClaims.UserId(User(new("sub", " "), new(ClaimTypes.NameIdentifier, " "), new(ClaimTypes.Name, " "))));
    }

    [Fact]
    public void Nobody_has_no_id()
    {
        Assert.Null(VetoableClaims.UserId(User(Array.Empty<Claim>())));
        Assert.Null(VetoableClaims.UserId(null));
    }
}
