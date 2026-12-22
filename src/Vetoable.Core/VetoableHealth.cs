using System.Collections.Concurrent;

namespace Vetoable;

/// <summary>What the startup checks found; Degraded when a guard was accepted as weak.</summary>
public sealed class VetoableHealth
{
    private readonly ConcurrentQueue<string> _warnings = new();
    public IReadOnlyCollection<string> Warnings => _warnings.ToArray();
    public bool Degraded => !_warnings.IsEmpty;

    /// <summary>How many databases the canary has checked in this process (it must have run before the first run).</summary>
    public int CanaryRuns => _canaryRuns;
    private int _canaryRuns;
    internal void CanaryRan() => Interlocked.Increment(ref _canaryRuns);
    internal void Warn(string message) => Warn(message, null);

    /// <summary>
    /// A warning whose log text carries a detail the settings page must not show (an address, a path): <paramref name="shown"/> is the
    /// fixed plain sentence the page gets instead (ADR 0030 §4); the log keeps <paramref name="message"/>.
    /// </summary>
    internal void Warn(string message, string? shown)
    {
        _warnings.Enqueue(message);
        _people.Enqueue((WarningKind, shown ?? message));
    }

    internal const string WarningKind = "warning", AdviceKind = "advice", NoteKind = "note";
    private readonly ConcurrentQueue<(string Kind, string Text)> _people = new();

    /// <summary>The same findings as people read them on the settings page: warnings, then advice, then notes, each without what only the log may hold.</summary>
    internal IReadOnlyList<(string Kind, string Text)> ForPeople =>
        _people.ToArray().OrderBy(e => e.Kind == WarningKind ? 0 : e.Kind == AdviceKind ? 1 : 2).ToList();

    private readonly ConcurrentDictionary<string, byte> _once = new(StringComparer.Ordinal);
    /// <summary>A warning said once per <paramref name="key"/> in this process.</summary>
    public void WarnOnce(string key, string message) { if (_once.TryAdd(key, 0)) Warn(message); }

    private readonly ConcurrentQueue<string> _notes = new();
    /// <summary>What Vetoable found at startup that is not a problem (which vetoable.json, ...).</summary>
    public IReadOnlyCollection<string> Notes => _notes.ToArray();
    internal void Note(string message) => Note(message, null);

    /// <summary>A note with a detail for the log only; <paramref name="shown"/> is what the settings page says.</summary>
    internal void Note(string message, string? shown)
    {
        _notes.Enqueue(message);
        _people.Enqueue((NoteKind, shown ?? message));
    }

    private readonly ConcurrentQueue<string> _advice = new();
    /// <summary>What Vetoable cannot check but the app should read: said as a warning at startup, and it does not degrade health.</summary>
    public IReadOnlyCollection<string> Advice => _advice.ToArray();
    internal void Advise(string message)
    {
        _advice.Enqueue(message);
        _people.Enqueue((AdviceKind, message));
    }
}
