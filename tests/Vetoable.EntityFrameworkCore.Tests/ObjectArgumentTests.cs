using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

public enum Urgency { Low, High }

/// <summary>What a MediatR command looks like: a record with init properties, passed as the one argument.</summary>
public sealed record RenameCommand
{
    public int Id { get; init; }
    public string? Title { get; init; }
    public Urgency Urgency { get; init; }
}

public sealed class RenameHandler
{
    public static RenameCommand? Seen;

    [AgentAction("todo.rename")]
    public Task Handle(RenameCommand request, CancellationToken ct)
    {
        Seen = request;
        return Task.CompletedTask;
    }
}

/// <summary>An object argument arrives as JSON written by an agent or a person: camelCase names, enums by name.</summary>
public class ObjectArgumentTests
{
    [Theory]
    [InlineData("""{"request":{"id":7,"title":"Pay rent","urgency":"High"}}""")]
    [InlineData("""{"request":{"Id":7,"Title":"Pay rent","Urgency":1}}""")]
    [InlineData("""{"request":{"ID":7,"TITLE":"Pay rent","urgency":"high"}}""")]
    public async Task An_object_argument_binds_whatever_the_case_of_its_names(string json)
    {
        var registry = new ActionRegistry([typeof(RenameHandler)]);
        RenameHandler.Seen = null;
        await using var sp = new ServiceCollection().AddScoped<RenameHandler>().BuildServiceProvider();
        await registry.InvokeAsync(sp, registry.CallJson("todo.rename", json), default);
        Assert.Equal(new RenameCommand { Id = 7, Title = "Pay rent", Urgency = Urgency.High }, RenameHandler.Seen);
    }
}
