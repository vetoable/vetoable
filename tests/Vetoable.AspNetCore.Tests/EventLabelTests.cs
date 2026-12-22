using System.Collections;
using System.Reflection;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// The audit log shows an entry as "who did what": the windows' catalog has the words for every event the core writes, in every
/// language it ships. An event without them would be shown by its code name ("RevertProposed").
/// </summary>
public class EventLabelTests
{
    /// <summary>The events of a suggestion's chain: every transition the chain check knows (it refuses any other), and a question's two.</summary>
    private static IEnumerable<string> Events()
    {
        var field = typeof(AuditFacts).GetField("Leads", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(field?.GetValue(null) is IDictionary, "AuditFacts.Leads (the events of a chain, by name) was renamed or changed its type: point this test at the new list.");
        return ((IDictionary)field!.GetValue(null)!).Keys.Cast<string>().Append(QuestionAudit.Asked).Append(QuestionAudit.Answered);
    }

    [Fact]
    public void Every_audit_event_has_its_words_in_every_catalog()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        var catalogs = Directory.GetFiles(Path.Combine(dir!.FullName, "web", "packages", "elements", "src", "catalog"), "*-records.ts");
        Assert.NotEmpty(catalogs);
        var events = Events().ToList();
        foreach (var known in new[] { "Proposed", "Applied", "RevertProposed", "Reverted", "Asked" }) Assert.Contains(known, events); // the list is the real one
        foreach (var catalog in catalogs)
        {
            var text = File.ReadAllText(catalog);
            // 'event.X': '…' with any of the three quotes on either side, and a value that is not empty.
            bool Said(string e) => System.Text.RegularExpressions.Regex.IsMatch(text, $@"['""`]event\.{e}['""`]\s*:\s*['""`][^'""`]");
            Assert.Empty(events.Where(e => !Said(e)).Select(e => $"{Path.GetFileName(catalog)}: event.{e}"));
        }
    }
}
