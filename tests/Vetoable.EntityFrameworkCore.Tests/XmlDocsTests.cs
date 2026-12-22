using System.Reflection;
using System.Runtime.Loader;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// Developers describe the domain once, in /// comments (ADR 0011): the summary of a type, property or method and the param
/// text of an argument, with a cref read as its last name and white space folded. Each test loads this assembly afresh, so the
/// file is really read (the docs of an assembly are read once per process).
/// </summary>
public class XmlDocsTests
{
    /// <summary>
    ///   Puts an order
    ///   on hold for <see cref="Order"/> review.
    /// </summary>
    public sealed class Documented
    {
        /// <summary>The order's number.</summary>
        public int Number { get; set; }

        /// <summary>Holds it.</summary>
        /// <param name="orderId">The order, by its <see cref="Order.Id"/>.</param>
        /// <param name="note">   </param>
        public void Hold(int orderId, string note) { }

        /// <summary>Checks it.</summary>
        public void Ping() { }

        public void Silent(int x) { }
    }

    private static Assembly Fresh(string? folder = null)
    {
        var path = typeof(XmlDocsTests).Assembly.Location;
        if (folder is not null)
        {
            var copy = Path.Combine(folder, Path.GetFileName(path));
            File.Copy(path, copy);
            path = copy;
        }
        return new AssemblyLoadContext(null, isCollectible: true).LoadFromAssemblyPath(path);
    }

    [Fact]
    public void Summaries_of_types_properties_and_methods_are_read_with_crefs_as_names_and_spaces_folded()
    {
        var a = Fresh();
        var documented = a.GetType(typeof(Documented).FullName!)!;
        Assert.Equal("Puts an order on hold for Order review.", XmlDocs.Of(documented));
        Assert.Equal("Money returned to a customer for an Order.", XmlDocs.Of(a.GetType(typeof(Refund).FullName!)!));
        Assert.Equal("The order's number.", XmlDocs.Of(documented.GetProperty("Number")!));
        Assert.Equal("Province code, e.g. ON.", XmlDocs.Of(a.GetType(typeof(TaxRate).FullName!)!.GetProperty("Region")!));
        Assert.Equal("Holds it.", XmlDocs.Of(documented.GetMethod("Hold")!));
        Assert.Equal("Checks it.", XmlDocs.Of(documented.GetMethod("Ping")!));
        Assert.Null(XmlDocs.Of(documented.GetMethod("Silent")!));
        Assert.Null(XmlDocs.Of(a.GetType(typeof(Shop).FullName!)!.GetProperty("Services")!));
    }

    [Fact]
    public void An_argument_is_described_by_its_param_text_and_an_empty_one_is_no_description()
    {
        var a = Fresh();
        var hold = a.GetType(typeof(Documented).FullName!)!.GetMethod("Hold")!.GetParameters();
        Assert.Equal("The order, by its Id.", XmlDocs.Of(hold[0]));
        Assert.Null(XmlDocs.Of(hold[1]));
        Assert.Null(XmlDocs.Of(a.GetType(typeof(Documented).FullName!)!.GetMethod("Silent")!.GetParameters()[0]));
        var refund = a.GetType(typeof(OrderService).FullName!)!.GetMethod("IssueRefund")!.GetParameters().Single(p => p.Name == "reason");
        Assert.Equal("Why the customer gets money back; shown to approvers.", XmlDocs.Of(refund));
        Assert.Null(XmlDocs.Of(a.GetType(typeof(OrderService).FullName!)!.GetConstructors()[0].GetParameters()[0])); // only methods' arguments
    }

    [Fact]
    public void Without_the_documentation_file_there_are_no_descriptions()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var a = Fresh(folder);
            Assert.Null(XmlDocs.Of(a.GetType(typeof(Refund).FullName!)!));
            Assert.Null(XmlDocs.Of(a.GetType(typeof(Documented).FullName!)!.GetMethod("Hold")!));
        }
        finally { try { Directory.Delete(folder, true); } catch (UnauthorizedAccessException) { } catch (IOException) { } }
    }
}
