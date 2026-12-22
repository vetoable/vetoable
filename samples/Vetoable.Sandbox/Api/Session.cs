using Vetoable.Sandbox.Cells;
using Vetoable.Sandbox.Identity;

namespace Vetoable.Sandbox.Api;

/// <summary>Answer of POST /sandbox/session and /sandbox/reset.</summary>
/// <param name="Created">A new cell was made (false: the cookie's cell is alive and kept).</param>
/// <param name="Expired">The cookie named a cell that is gone: the SPA says "Your sandbox expired after an hour - here's a fresh one".</param>
/// <param name="Restarted">...and this process never had it: the host restarted (cells live in memory), QA M3.</param>
/// <param name="Typer">On Replay: this tab types the story's scene-1 message; a tab that joined the same Replay only follows (QA F1).</param>
/// <param name="Tokens">Each person's sign-in for the library's windows (Bearer), for this cell only: they change with the cell.</param>
public sealed record SessionInfo(string CellId, bool Created, bool Expired, int IdleMinutes, string Currency, IReadOnlyList<SandboxPerson> People, bool Restarted = false, bool Typer = false)
{
    public IReadOnlyDictionary<string, string> Tokens { get; init; } = new Dictionary<string, string>();
}

public sealed record ResetRequest(bool Replay);

public static class Session
{
    /// <summary>POST /sandbox/session: keep the visitor's live cell, or make one and set the cookie.</summary>
    public static async Task<IResult> OpenAsync(HttpContext http, CellRegistry cells, SandboxSession session, SandboxOptions options, CellCreationLimiter limiter)
    {
        var id = session.Read(http.Request);
        var found = id is null ? null : await cells.FindAsync(id);
        if (id is not null && found is CellLookup.Found)
            return Results.Ok(Info(session, id, created: false, expired: false, options));
        if (limiter.Refuse(http) is { } tooMany) return tooMany;
        var cell = await cells.CreateAsync(http.RequestAborted);
        session.Issue(http.Response, cell.Id);
        return Results.Created("/sandbox/state", Info(session, cell.Id, created: true, expired: id is not null, options) with
        {
            Restarted = found is CellLookup.Gone { Reason: "restarted" },
        });
    }

    /// <summary>POST /sandbox/reset: the old cell is destroyed (its streams hear "reset"), a fresh one takes its place.</summary>
    /// <remarks>Body { replay: true }: "Replay the story" - the old cell's streams hear "replay", so every tab starts the story (QA T3).</remarks>
    public static async Task<IResult> ResetAsync(HttpContext http, CellRegistry cells, SandboxSession session, SandboxOptions options, CellCreationLimiter limiter)
    {
        var old = session.Read(http.Request);
        if (!cells.RecentlyReplaced(old) && limiter.Refuse(http) is { } tooMany) return tooMany; // joining makes no new cell
        var replay = false;
        if (http.Request.HasJsonContentType() && http.Request.ContentLength is not 0)
        {
            try { replay = (await http.Request.ReadFromJsonAsync<ResetRequest>(http.RequestAborted))?.Replay == true; }
            catch (System.Text.Json.JsonException) { return Results.Problem(detail: "The body is { \"replay\": true } or nothing.", statusCode: StatusCodes.Status400BadRequest); }
        }
        // New cell and cookie first; the old cell ends only after this answer is sent, so the tab that asked never hears
        // "reset" while it still holds the old cookie (QA B1: it then re-read with the dead cookie and got 410).
        // Two tabs resetting the same cell at once get the same new one (QA F1); only the first ends the old cell, and on Replay
        // only its tab types the story's message (Typer) - the others follow.
        var (cell, first) = await cells.ReplaceAsync(old, http.RequestAborted);
        session.Issue(http.Response, cell.Id);
        if (first && old is not null && old != cell.Id) http.Response.OnCompleted(() => cells.RemoveAsync(old, replay ? "replay" : "reset"));
        return Results.Created("/sandbox/state", Info(session, cell.Id, created: first, expired: false, options) with { Typer = replay && first });
    }

    private static SessionInfo Info(SandboxSession session, string cellId, bool created, bool expired, SandboxOptions options) =>
        new(cellId, created, expired, options.IdleMinutes, "USD", SandboxSignIn.People)
        {
            Tokens = SandboxSignIn.People.ToDictionary(p => p.Id, p => session.Token(cellId, p.Id)),
        };
}
