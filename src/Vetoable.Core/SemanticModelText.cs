using System.Security.Cryptography;
using System.Text;

namespace Vetoable;

/// <summary>Canonical hash and a human-readable export of the semantic model ("what the agent sees").</summary>
public static class SemanticModelText
{
    public static SemanticModel Create(IEnumerable<SemanticEntity> entities, IEnumerable<SemanticAction> actions)
    {
        var e = entities.OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
        var a = actions.OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
        return new SemanticModel(e, a, Hash(e, a));
    }

    private static string Hash(IReadOnlyList<SemanticEntity> entities, IReadOnlyList<SemanticAction> actions)
    {
        var sb = new StringBuilder();
        foreach (var e in entities)
        {
            sb.Append("E|").Append(e.Name).Append('|').Append(e.ReadOnly).Append('|').Append(e.Description).Append('\n');
            foreach (var f in e.Fields.OrderBy(f => f.Name, StringComparer.Ordinal))
                sb.Append("F|").Append(f.Name).Append('|').Append(f.Type).Append('|').Append(f.Required).Append('|')
                  .Append(f.IsKey).Append('|').Append(f.ReadOnly).Append('|').Append(f.Sensitive).Append('|')
                  .Append(f.MaxLength).Append('|').Append(string.Join(",", f.EnumValues ?? [])).Append('|').Append(f.Description).Append(f.DirectEdit ? "|direct" : "").Append(f.Stamped is { } k ? "|stamped:" + k : "").Append('\n');
            foreach (var r in e.Relationships.OrderBy(r => r.Name, StringComparer.Ordinal))
                sb.Append("R|").Append(r.Name).Append('|').Append(r.Target).Append('|').Append(r.Kind).Append('|')
                  .Append(string.Join(",", r.ForeignKey)).Append('\n');
        }
        foreach (var a in actions)
            sb.Append("A|").Append(a.Name).Append('|').Append(a.SignatureHash).Append('|').Append(a.Category).Append('|')
              .Append(a.RequiredApprovals).Append('|').Append(a.Description).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>Markdown view of the model, for developers to check what agents will see.</summary>
    public static string ToMarkdown(SemanticModel model)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Semantic model").AppendLine().AppendLine($"Hash: `{model.Hash[..12]}`").AppendLine();
        foreach (var e in model.Entities)
        {
            sb.Append("## ").Append(e.Name).AppendLine(e.ReadOnly ? " (read-only)" : "");
            if (e.Description is { } d) sb.AppendLine(d);
            sb.AppendLine().AppendLine("| Field | Type | Notes |").AppendLine("|---|---|---|");
            foreach (var f in e.Fields)
            {
                var notes = new List<string>();
                if (f.IsKey) notes.Add("key");
                if (f.Required) notes.Add("required");
                if (f.ReadOnly) notes.Add("read-only");
                if (f.Sensitive) notes.Add("sensitive");
                if (f.DirectEdit) notes.Add("direct edit");
                if (f.MaxLength is { } m) notes.Add($"max {m}");
                if (f.EnumValues is { Count: > 0 } ev) notes.Add(string.Join(" / ", ev));
                if (f.Description is { } fd) notes.Add(fd);
                sb.AppendLine($"| {f.Name} | {f.Type} | {string.Join("; ", notes)} |");
            }
            foreach (var r in e.Relationships)
                sb.AppendLine().Append("- → ").Append(r.Name).Append(": ").Append(r.Kind == RelationshipKind.Many ? "many " : "one ").Append(r.Target);
            sb.AppendLine().AppendLine();
        }
        if (model.Actions.Count > 0)
        {
            sb.AppendLine("## Actions").AppendLine();
            foreach (var a in model.Actions)
            {
                var ps = string.Join(", ", a.Parameters.Select(p => $"{p.Name}: {p.Type}{(p.Required ? "" : "?")}"));
                sb.AppendLine($"- `{a.Name}({ps})` — {a.Description} [{a.Category}{(a.RequiredApprovals is { } n ? $", {n} approvals" : "")}]");
            }
        }
        return sb.ToString();
    }
}
