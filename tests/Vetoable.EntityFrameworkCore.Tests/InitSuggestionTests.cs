using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// `vetoable init` (ADR 0011 §5): each name rule suggests a kind and says why in the source a person reads. The table
/// below is the product's promise, written out, not read from the code.
/// </summary>
public class InitSuggestionTests
{
    public sealed class Member
    {
        public int Id { get; set; }
        public string? Password { get; set; }
        public string? ClientSecret { get; set; }
        public string? RefreshToken { get; set; }
        public string? ApiKey { get; set; }
        public string? Salt { get; set; }
        public string? SecurityStamp { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? Mobile { get; set; }
        public string? Ssn { get; set; }
        public string? PassportNo { get; set; }
        public string? Iban { get; set; }
        public string? AccountNumber { get; set; }
        public string? CardNumber { get; set; }
        public decimal Salary { get; set; }
        public DateOnly BirthDate { get; set; }
        public string? Address { get; set; }
        public string? Street { get; set; }
        public string? PostalCode { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? FullName { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? CreatedBy { get; set; }
        public DateTime UpdatedAt { get; set; }
        public DateTime ModifiedAt { get; set; }
        public byte[]? RowVersion { get; set; }
        public string? CreatedByEmail { get; set; }
        public string? Title { get; set; }
        public Badge Badge { get; set; } = new();
    }

    public sealed class Badge { public string? Token { get; set; } }

    public sealed class ApiToken { public string Token { get; set; } = ""; public string? Label { get; set; } }

    private sealed class Db(DbContextOptions<Db> o) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<Member>().OwnsOne(m => m.Badge);
            b.Entity<Member>().Property<string>("ShadowEmail");
            b.Entity<ApiToken>().HasKey(t => t.Token);
            b.AddVetoable();
        }
    }

    private static Microsoft.EntityFrameworkCore.Metadata.IModel Model()
    {
        using var db = new Db(new DbContextOptionsBuilder<Db>().UseSqlite("DataSource=:memory:").Options);
        return db.Model;
    }

    public static TheoryData<string, string, string> Rules => new()
    {
        { "Password", "hidden", "a secret" }, { "ClientSecret", "hidden", "a secret" }, { "RefreshToken", "hidden", "a secret" },
        { "ApiKey", "hidden", "a secret" }, { "Salt", "hidden", "a secret" }, { "SecurityStamp", "hidden", "a secret" },
        { "Email", "sensitive", "personal" }, { "Phone", "sensitive", "personal" }, { "Mobile", "sensitive", "personal" },
        { "Ssn", "sensitive", "personal" }, { "PassportNo", "sensitive", "personal" }, { "Iban", "sensitive", "personal" },
        { "AccountNumber", "sensitive", "personal" }, { "CardNumber", "sensitive", "personal" }, { "Salary", "sensitive", "personal" },
        { "BirthDate", "sensitive", "personal" }, { "Address", "sensitive", "personal" }, { "Street", "sensitive", "personal" },
        { "PostalCode", "sensitive", "personal" }, { "FirstName", "sensitive", "personal" }, { "LastName", "sensitive", "personal" },
        { "FullName", "sensitive", "personal" },
        { "CreatedAt", "readOnly", "set by the app" }, { "CreatedBy", "readOnly", "set by the app" }, { "UpdatedAt", "readOnly", "set by the app" },
        { "ModifiedAt", "readOnly", "set by the app" }, { "RowVersion", "readOnly", "set by the database" },
        { "CreatedByEmail", "sensitive", "personal" }, // personal data outranks "set by the app"
    };

    [Theory, MemberData(nameof(Rules))]
    public void Each_name_rule_suggests_its_kind_and_says_why(string field, string kind, string why)
    {
        var f = VetoableInit.Suggest(Model(), null).Entities["Member"].Fields[field];
        Assert.Equal((kind == "hidden", kind == "sensitive", kind == "readOnly"), (f.Hidden == true, f.Sensitive == true, f.ReadOnly == true));
        Assert.Equal($"suggested by init: the name '{field}' looks {why}; check it", f.Source);
    }

    [Fact]
    public void Only_matching_plain_fields_are_suggested_and_the_entity_says_where_it_came_from()
    {
        var json = VetoableInit.Suggest(Model(), null);
        Assert.Equal(["Member"], json.Entities.Keys); // ApiToken's only match is its key; Vetoable's own tables are never suggested
        var member = json.Entities["Member"];
        Assert.Equal("vetoable init", member.Source);
        // not Title, not the shadow field; a field of an owned type is named by its path (ADR 0027 §3)
        Assert.Equal(Rules.Select(r => (string)r[0]).Append("Badge.Token").Order(), member.Fields.Keys.Order());
        Assert.True(member.Fields["Badge.Token"].Hidden);
    }

    [Fact]
    public void What_a_person_wrote_wins_and_is_kept()
    {
        var mine = new VetoableJson.JsonField { Sensitive = false, Source = "Sam: not personal here" };
        var existing = new VetoableJson { Entities = { ["Member"] = new VetoableJson.JsonEntity { Description = "A member", Fields = { ["Email"] = mine } } } };
        var json = VetoableInit.Suggest(Model(), existing);
        Assert.Same(existing, json);
        Assert.Same(mine, json.Entities["Member"].Fields["Email"]);
        Assert.Equal(("A member", null), (json.Entities["Member"].Description, json.Entities["Member"].Source));
        Assert.True(json.Entities["Member"].Fields["Phone"].Sensitive);
    }

    [Fact]
    public void The_suggestions_always_go_next_to_the_file_the_app_reads()
    {
        var path = Path.Combine("app", "vetoable.json");
        Assert.Equal(Path.Combine("app", "vetoable.suggested.json"), VetoableInit.TargetFor(path)); // whether or not vetoable.json exists
    }
}
