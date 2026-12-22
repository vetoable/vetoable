using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>Review E2-1: a composite key reads back as the parts it was made of, whatever the parts hold.</summary>
public class CompositeKeyTests
{
    [Theory]
    [InlineData(new[] { "bob", "admin" }, "bob,admin")]
    [InlineData(new[] { "a,b", "c" }, @"a\,b,c")]
    [InlineData(new[] { "a", "b,c" }, @"a,b\,c")]
    [InlineData(new[] { @"x\", "y" }, @"x\\,y")]
    [InlineData(new[] { "", "" }, ",")]
    public void A_key_joins_and_splits_back_to_its_parts(string[] parts, string key)
    {
        Assert.Equal(key, RecordKey.Join(parts));
        Assert.Equal(parts, RecordKey.Split(key, parts.Length));
    }

    [Fact]
    public void One_part_is_the_value_as_it_is_and_a_malformed_key_is_refused()
    {
        Assert.Equal("a,b", RecordKey.Join(["a,b"]));
        Assert.Equal(["a,b"], RecordKey.Split("a,b", 1));
        Assert.Throws<FormatException>(() => RecordKey.Split("a,b,c", 2));
        Assert.Throws<FormatException>(() => RecordKey.Split(@"a\b,c", 2));
    }

    [Fact]
    public async Task Two_rows_whose_parts_differ_only_by_where_the_comma_is_are_two_records_through_apply_and_revert()
    {
        await using var shop = new Shop();
        var jordan = Principal.Human("jordan");
        var one = await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "a,b", role = "c" }), jordan, InitiatorKind.Human);
        var two = await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "a", role = "b,c" }), jordan, InitiatorKind.Human);
        Assert.Equal(@"a\,b,c", one.Diff.Changes.Single().Key);
        Assert.Equal(@"a,b\,c", two.Diff.Changes.Single().Key);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        async Task<List<Guid>> Of(string key) => (await store.ListPageAsync(new ChangeSetPageQuery(Enum.GetValues<ChangeSetStatus>(), 10,
            Record: new RecordRef("UserRole", key)), default)).Select(c => c.Id).ToList();
        Assert.Equal([one.Id], await Of(@"a\,b,c"));
        Assert.Equal([two.Id], await Of(@"a,b\,c"));

        foreach (var cs in new[] { one, two })
            Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"))).Status);
        Assert.Equal(2, shop.Query(db => db.UserRoles.Count()));
        var rows = shop.Services.GetRequiredService<IRowScopeCheck>();
        Assert.True(await rows.CanSeeRowAsync(jordan, new RecordRef("UserRole", @"a\,b,c"), default)); // the key parses back
        var revert = await shop.Vetoable.ProposeRevertAsync(one.Id, Principal.Human("priya"));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(revert.Id, Principal.Human("marcus"))).Status);
        Assert.Equal([("a", "b,c")], shop.Query(db => db.UserRoles.Select(r => new { r.UserId, r.Role }).ToList()).Select(r => (r.UserId, r.Role)));
    }
}

public class LongKeyTests
{
    [Fact]
    public async Task A_key_too_long_for_the_index_is_said_once_in_the_health_and_the_change_is_still_made()
    {
        await using var shop = new Shop();
        var jordan = Principal.Human("jordan");
        var userId = new string('u', RecordRef.MaxKeyLength + 1);
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId, role = "a" }), jordan, InitiatorKind.Human);
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId, role = "b" }), jordan, InitiatorKind.Human);
        var health = shop.Services.GetRequiredService<VetoableHealth>();
        Assert.Single(health.Warnings, w => w.Contains("UserRole") && w.Contains("record index"));
        Assert.Equal(2, shop.Query(db => db.Set<ChangeSetRow>().Count()));
    }
}
