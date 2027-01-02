namespace Vetoable.Evidence.Tests;

/// <summary>Seeded random inputs with the text and values that break hand-written formats: quotes, escapes, controls, lone surrogates, emoji.</summary>
public static class RandomInputs
{
    private static readonly string[] Pieces =
    [
        "", "a", "Zoë", "Café", "R&D", "<\"x\">", "it's", "5+5", "a,b", "\\", "\\,", "tab\there", "line\nbreak", "\r", "\u0000", "\u001f", "\u007f",
        "\u2028", "😀", "\ud83d", "\udc00", "e\u0301", "é", "+1", "{\"a\":1}", "null", "1048", "-86.4", " ", "\b\f",
    ];

    public static string Text(Random r)
    {
        var n = r.Next(0, 4);
        return string.Concat(Enumerable.Range(0, n).Select(_ => Pieces[r.Next(Pieces.Length)]));
    }

    public static string? MaybeText(Random r) => r.Next(5) == 0 ? null : Text(r);

    public static string Hex(Random r)
    {
        var b = new byte[32];
        r.NextBytes(b);
        return string.Concat(b.Select(x => x.ToString("x2")));
    }

    public static Diff Diff(Random r)
    {
        var changes = Enumerable.Range(0, r.Next(0, 5)).Select(_ => new EntityChange(Text(r), r.Next(3) == 0 ? "+" + r.Next(1, 9) : Text(r), (ChangeKind)r.Next(3),
            Enumerable.Range(0, r.Next(0, 4)).Select(_ => new FieldChange(Text(r), MaybeText(r), MaybeText(r)) { Ref = r.Next(4) == 0 ? Text(r) : null }).ToList())
        {
            DisplayName = MaybeText(r), PlaceholderKey = r.Next(3) switch { 0 => null, 1 => true, _ => false },
        }).ToList();
        var effects = Enumerable.Range(0, r.Next(0, 3)).Select(_ => new PlannedEffect(Text(r), Text(r), r.Next(2) == 0 ? "{}" : "{\"to\":\"" + r.Next() + "\"}")).ToList();
        return new Diff(changes, effects)
        {
            Replay = Enumerable.Range(0, r.Next(0, 3)).Select(_ => Text(r)).ToList(),
            Declared = Enumerable.Range(0, r.Next(0, 3)).Select(_ => Text(r) + ".F:time").ToList(),
        };
    }

    public static DateTimeOffset Time(Random r) =>
        new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks((long)(r.NextDouble() * TimeSpan.FromDays(3650).Ticks)).ToOffset(TimeSpan.FromMinutes(r.Next(-14 * 4, 14 * 4) * 15));

    public static AuditDraft Draft(Random r) => new(Guid.NewGuid(), r.Next(4) == 0 ? "pro.Noted" : Text(r), Text(r), Time(r), r.Next(2) == 0 ? "{}" : "{\"reason\":\"" + r.Next() + "\"}");

    public enum Kind { Low, High, Mixed }

    public static object? Value(Random r)
    {
        var b = new byte[8];
        r.NextBytes(b);
        return r.Next(20) switch
        {
            0 => null,
            1 => Text(r),
            2 => r.Next(2) == 0,
            3 => (char)r.Next(32, 0xD7FF),
            4 => new decimal(r.Next(), r.Next(), r.Next(), r.Next(2) == 0, (byte)r.Next(29)),
            5 => BitConverter.ToDouble(b, 0),
            6 => BitConverter.ToSingle(b, 0),
            7 => Math.Round(r.NextDouble() * Math.Pow(10, r.Next(-6, 18)), r.Next(0, 5)),
            8 => Time(r).UtcDateTime,
            9 => DateTime.SpecifyKind(Time(r).DateTime, (DateTimeKind)r.Next(3)),
            10 => Time(r),
            11 => TimeSpan.FromTicks(BitConverter.ToInt64(b, 0) / 1000),
            12 => new Guid(b.Concat(b).ToArray()),
            13 => (Kind)r.Next(3),
            14 => BitConverter.ToInt64(b, 0),
            15 => BitConverter.ToUInt64(b, 0),
            16 => (short)r.Next(short.MinValue, short.MaxValue),
            17 => b,
            18 => new List<string?> { Text(r), null, Text(r) },
            _ => new[] { (decimal)r.Next(), r.Next() / 7m },
        };
    }

    public static ChangeSet Suggestion(Random r)
    {
        var author = r.Next(3) switch { 0 => Principal.Human(Text(r) + "h"), 1 => Principal.Agent("agent:" + Text(r)), _ => Principal.Human("sam").Via(Principal.Agent("agent:x")) };
        var created = Time(r);
        var diff = Diff(r);
        return new ChangeSet
        {
            Id = Guid.NewGuid(), Version = r.Next(1, 9), Status = (ChangeSetStatus)r.Next(9), Author = author, Initiator = (InitiatorKind)r.Next(3),
            Action = new ActionCall(Text(r), Hex(r), "{\"id\":" + r.Next() + "}", (ActionCategory)r.Next(3)), Diff = diff, Fingerprint = DiffFingerprint.Compute(diff),
            RequiredApprovals = r.Next(1, 3), CreatedAtUtc = created, ExpiresAtUtc = created.AddDays(r.Next(1, 30)),
            Approvals = Enumerable.Range(0, r.Next(0, 3)).Select(_ => new Approval(Text(r), (Decision)r.Next(2), Time(r), MaybeText(r)) { Fingerprint = r.Next(2) == 0 ? null : Hex(r) }).ToList(),
            RevertOf = r.Next(4) == 0 ? Guid.NewGuid() : null,
            Origin = r.Next(2) == 0 ? ChangeSetOrigin.None : new ChangeSetOrigin { IsTrial = r.Next(2) == 0, RunId = MaybeText(r), Instructions = [new InstructionRef("lesson", "x" + r.Next(), r.Next(1, 4))] },
            ApplyRequested = r.Next(2) == 0, Attempts = r.Next(3), NextAttemptAtUtc = r.Next(2) == 0 ? null : Time(r),
            AppliedDiff = r.Next(3) == 0 ? Diff(r) : null, ModelHash = r.Next(2) == 0 ? null : Hex(r), StatusReason = MaybeText(r),
            Moved = r.Next(4) == 0 ? new DataDifference("was", Text(r), Text(r), r.Next(2) == 0, MaybeText(r), MaybeText(r), MaybeText(r)) : null,
            ReasonForPeopleOnly = r.Next(2) == 0,
        };
    }
}
