using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests;

/// <summary>
/// GitHub #182. The monitor's Calls tab filters collections, functions and operations in the grid's own columns
/// rather than in drop-downs above it, which grew with every value seen; the Collections tab filters the database only
/// with its drop-down, not a second time in the column. Pinned by reading the view source (see
/// <see cref="BlazorSourceFiles"/>).
/// </summary>
public class BlazorMonitorGridFilterTests
{
    private static readonly Regex Comments = new(@"@\*.*?\*@|//[^\r\n]*", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex Grid = new(@"<RadzenDataGrid\b([^>]*)>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex Column = new(@"<RadzenDataGridColumn\b([^>]*)>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex DropDownBinding = new(@"<RadzenDropDown\b[^>]*?@bind-Value=""?@?(\w+)", RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void CallsTab_FiltersConfigurationCollectionFunctionAndOperationInTheGrid()
    {
        //Arrange
        var source = Source("CallView.razor");

        //Act
        var filterable = FilterableColumns(source);

        //Assert
        filterable.Should().BeEquivalentTo(["Configuration", "Collection", "Function", "Operation"], "the Sources and Databases drop-downs cover those columns, and no other column needs a filter");
    }

    [Fact]
    public void CallsTab_KeepsOnlyTheSourcesAndDatabasesDropDowns()
    {
        //Arrange
        var source = Source("CallView.razor");

        //Act
        var boundTo = DropDownBinding.Matches(source).Select(x => x.Groups[1].Value).ToArray();

        //Assert
        boundTo.Should().BeEquivalentTo(["SelectedSources", "SelectedDatabases"]);
        source.Should().NotContain("SelectedCollections").And.NotContain("SelectedFunctions").And.NotContain("SelectedOperations");
    }

    [Fact]
    public void CollectionsTab_FiltersTheDatabaseOnlyWithItsDropDown()
    {
        //Arrange
        var source = Source("CollectionView.razor");

        //Act
        var filterable = FilterableColumns(source);
        var boundTo = DropDownBinding.Matches(source).Select(x => x.Groups[1].Value).ToArray();

        //Assert
        filterable.Should().Contain("Collection").And.NotContain("Database");
        boundTo.Should().Contain("SelectedDatabases");
    }

    private static string Source(string fileName)
    {
        var file = BlazorSourceFiles.All().Single(x => Path.GetFileName(x) == fileName);
        return Comments.Replace(File.ReadAllText(file), string.Empty);
    }

    private static string[] FilterableColumns(string source)
    {
        var grids = Grid.Matches(source);
        grids.Should().ContainSingle("each view has one grid");
        if (Attribute(grids[0].Groups[1].Value, "AllowFiltering") != "true") return [];

        var columns = Column.Matches(source).Select(x => x.Groups[1].Value).ToArray();
        columns.Should().NotBeEmpty();
        return columns
            .Where(x => Attribute(x, "Filterable") != "false")
            .Select(x => Attribute(x, "Title"))
            .ToArray();
    }

    private static string Attribute(string attributes, string name)
    {
        var match = Regex.Match(attributes, $@"\b{name}=""([^""]*)""");
        return match.Success ? match.Groups[1].Value : null;
    }
}
