using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests.Frozen;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// A library upgrade must not make waiting suggestions look out of date (ADR 0028 §8): the signature of an action and the fingerprint of
/// a diff of entities that declare nothing are what they were before declarations existed. The frozen schema-6 rows were written then;
/// the test shop declares stamped fields (<see cref="Ledger"/>), and still reproduces them.
/// </summary>
public class SignatureKnownAnswerTests
{
    [Fact]
    public async Task An_action_signs_as_the_frozen_rows_did_whatever_the_app_declares()
    {
        await using var shop = new Shop();
        Assert.True(shop.Services.GetRequiredService<StampedColumns>().Any); // this app does declare
        var rows = FrozenRows.Read().ChangeSets.Where(r => shop.Actions.CurrentSignatureHash(r.ActionName) is not null).ToList();
        Assert.NotEmpty(rows);
        foreach (var row in rows)
            Assert.Equal(Regex.Match(row.Json, "\"SignatureHash\":\"([0-9a-f]+)\"").Groups[1].Value, shop.Actions.CurrentSignatureHash(row.ActionName));
    }

    [Fact]
    public void The_fingerprint_of_a_diff_of_undeclared_entities_is_the_frozen_rows_own()
    {
        var rows = FrozenRows.Read().ChangeSets;
        Assert.NotEmpty(rows);
        foreach (var cs in rows.Select(EfChangeSetStore<ShopDb>.FromRow))
        {
            Assert.Empty(cs.Diff.Declared);
            Assert.True(DiffFingerprint.Matches(cs.Diff, cs.Fingerprint), $"{cs.Id}: the stored fingerprint is no longer the diff's");
        }
    }
}
