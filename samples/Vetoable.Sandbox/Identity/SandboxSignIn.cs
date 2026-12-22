using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Identity;

/// <summary>Someone the visitor can act as. The role is what the screen says next to the name.</summary>
public sealed record SandboxPerson(string Id, string Name, string Role, bool MayApprove);

/// <summary>
/// Who acts in the sandbox (design §5, replaces the dev sample's X-Demo-User, which this host never references). A request is
/// a person only with (1) a valid vsbx cookie whose cell is alive and (2) X-Sandbox-As naming one of three people. Playing
/// Nora is allowed, but only inside your own copy of the shop: the role protects the story, not data. That an author never
/// approves their own change is Vetoable's own rule, checked by the library, not here.
/// </summary>
public sealed class SandboxSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    SandboxSession session, CellRegistry cells) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "sandbox";
    public const string Header = "X-Sandbox-As";

    public static readonly IReadOnlyList<SandboxPerson> People =
    [
        new("priya", "Priya Raman", "Support", MayApprove: false),
        new("nora", "Nora Lind", "Store manager", MayApprove: true),
        new("marcus", "Marcus Bell", "Operations lead", MayApprove: true),
    ];

    public static SandboxPerson? Find(string id) => People.FirstOrDefault(p => p.Id == id);

    /// <summary>The claim the staff gate asks for (Program: the vetoable:staff policy). The shop's customers never have it.</summary>
    public const string StaffClaim = "sandbox_staff";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // The library's windows sign in with a person's token (cell and person in one); the sandbox's own SPA with the cookie
        // plus X-Sandbox-As. Without either, nobody: a shop visitor (a customer) is never staff.
        string who, cell;
        if (session.ReadToken(Request) is { } token) (cell, who) = token;
        else
        {
            who = Request.Headers[Header].ToString();
            if (who.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
            if (session.Read(Request) is not { } c) return Task.FromResult(AuthenticateResult.Fail("No live sandbox session."));
            cell = c;
        }
        if (People.FirstOrDefault(p => p.Id == who) is not { } person)
            return Task.FromResult(AuthenticateResult.Fail($"{Header} must be one of: {string.Join(", ", People.Select(p => p.Id))}."));
        if (!cells.Exists(cell)) return Task.FromResult(AuthenticateResult.Fail("No live sandbox session."));
        // scp marks a signed-in person for the library's TokenIdentity.HasUserSignIn; sub is who Vetoable sees.
        var identity = new ClaimsIdentity([new Claim("sub", person.Id), new Claim("name", person.Name), new Claim("scp", "sandbox"), new Claim(StaffClaim, "true")],
            Scheme, "sub", "role");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
    }
}
