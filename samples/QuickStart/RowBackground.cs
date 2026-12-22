using Vetoable.EntityFrameworkCore;

namespace QuickStart;

public static class RowBackground
{
    public static void Register(WebApplicationBuilder builder)
    {
        // row: background
        builder.Services.AddVetoableBackground<ShopContext>();
        // end row
    }
}
