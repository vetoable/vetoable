namespace Vetoable.AspNetCore;

/// <summary>The open streams per person, oldest first.</summary>
internal sealed class StreamRegistry(int max)
{
    private readonly Dictionary<string, LinkedList<CancellationTokenSource>> _byPerson = new(StringComparer.Ordinal);

    public (string Person, LinkedListNode<CancellationTokenSource> Node) Add(string person, CancellationTokenSource stream)
    {
        var evict = new List<CancellationTokenSource>();
        LinkedListNode<CancellationTokenSource> node;
        lock (_byPerson)
        {
            if (!_byPerson.TryGetValue(person, out var list)) _byPerson[person] = list = new();
            node = list.AddLast(stream);
            while (list.Count > max)
            {
                evict.Add(list.First!.Value);
                list.RemoveFirst();
            }
        }
        foreach (var oldest in evict)
        {
            try { oldest.Cancel(); } // outside the lock: cancellation runs callbacks
            catch (ObjectDisposedException) { } // that stream ended meanwhile
        }
        return (person, node);
    }

    public void Remove((string Person, LinkedListNode<CancellationTokenSource> Node) slot)
    {
        lock (_byPerson)
        {
            if (slot.Node.List is { } list)
            {
                list.Remove(slot.Node);
                if (list.Count == 0) _byPerson.Remove(slot.Person);
            }
        }
    }
}
