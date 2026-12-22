using Microsoft.Extensions.AI;
using Vetoable.Agent;

namespace QuickStart;

public static class RowAssistant
{
    public static void Register(WebApplicationBuilder builder, IChatClient client)
    {
        // row: assistant
        builder.Services.AddSingleton<IChatClient>(client); builder.Services.AddVetoableAgent();
        // end row
    }
}
