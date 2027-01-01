using System.Text;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The text functions and the collation AppBlocks adds to SQLite: what folding does to a letter, the order of French and English words,
/// every route to a connection carrying them, and SQLite's own functions and the files that index them left alone.
/// </summary>
public sealed class SqliteTextTests
{
    // In dictionary order by the rules of French (Canada), which compares accents from the end of the word.
    private static readonly string[] Ordered = ["abri", "Abri", "Ça", "Coeur", "Cœur", "cote", "côte", "coté", "côté", "École de vol", "école primaire", "Édifice 9", "Équipe", "Etat-major", "Zoo"];

    [Theory]
    [InlineData("École", "ecole")]
    [InlineData("ÉDIFICE 9", "edifice 9")]
    [InlineData("Cœur", "coeur")]
    [InlineData("ŒUVRE", "oeuvre")]
    [InlineData("Lætitia", "laetitia")]
    [InlineData("Noël, à l’été", "noel, a l'ete")]
    [InlineData("12\u00A0000\u202F$", "12 000 $")]
    [InlineData("E\u0301cole", "ecole")]
    [InlineData("Việt", "viet")]
    [InlineData("Straße", "strasse")]
    [InlineData("ΆΛΦΑ Ёж", "αλφα еж")]
    [InlineData("한글 日本 😀", "한글 日本 😀")]
    [InlineData("100%_\\A", "100%_\\a")]
    [InlineData("already plain", "already plain")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void Folding_drops_case_accents_and_ligatures_and_nothing_else(string? text, string? folded)
    {
        Assert.Equal(folded, SqliteText.Fold(text));
        Assert.Equal(folded, SqliteText.Fold(folded));
    }

    [Fact]
    public void Every_accented_Latin_letter_folds_to_the_letter_Unicode_builds_it_from()
    {
        for (var letter = '\u00C0'; letter <= '\u017F'; letter++)
        {
            var folded = SqliteText.Fold(letter.ToString())!;
            var parts = letter.ToString().Normalize(NormalizationForm.FormD);
            if (parts.Length > 1) Assert.Equal(char.ToLowerInvariant(parts[0]).ToString(), folded);
            else if (char.IsLetter(letter)) Assert.True(folded.All(char.IsAsciiLetterLower), $"{letter} folds to {folded}.");
        }
    }

    [Theory]
    [InlineData("fr-CA")]
    [InlineData("")]
    public void The_collation_sorts_as_a_French_dictionary_does_and_is_a_total_order(string culture)
    {
        var compare = culture.Length == 0 ? SqliteText.WithoutCultures : SqliteText.Comparer(culture)!;
        var sorted = Ordered.Reverse().ToArray();
        Array.Sort(sorted, compare);
        // Without language data the accents of cote, côte, coté and côté are compared from the start of the word.
        Assert.Equal(culture.Length == 0 ? Ordered.Select(word => word switch { "côte" => "coté", "coté" => "côte", _ => word }) : Ordered, sorted);
        // A word with an invisible character is equal by the rules, and still has one place.
        Assert.NotEqual(0, compare("cote", "co\u200Dte"));
        Assert.Equal(-Math.Sign(compare("cote", "co\u200Dte")), Math.Sign(compare("co\u200Dte", "cote")));
        Assert.Equal(0, compare("Équipe", "Équipe"));
    }

    [Fact]
    public void The_sort_culture_is_a_setting_and_an_unknown_one_is_refused_by_name()
    {
        Assert.True(SqliteText.Comparer("fr-CA")!("Östen", "Zoo") < 0);
        Assert.True(SqliteText.Comparer("sv-SE")!("Östen", "Zoo") > 0);
        Assert.Null(SqliteText.Comparer("no-such-culture"));
        var refused = Assert.Throws<InvalidOperationException>(() => SqliteText.UseSortCulture("no-such-culture"));
        Assert.Contains("AppBlocks:SqliteSortCulture", refused.Message);
        Assert.Contains("no-such-culture", refused.Message);
    }

    [Fact]
    public void Every_route_to_a_SQLite_connection_carries_the_functions_and_the_collation()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-sqlite-text-").FullName;
        var file = Path.Combine(root, "words.db");
        using (var connection = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            connection.Open();
            Scalar(connection, "CREATE TABLE WORDS (WORD TEXT); INSERT INTO WORDS VALUES " + string.Join(", ", Ordered.Reverse().Select(word => $"('{word}')")));
        }
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:Words"] = $"Data Source={file};Pooling=False", ["ConnectionStrings:Words_ProviderName"] = "sqlite",
        }).Build();
        var collection = new ServiceCollection();
        collection.AddSingleton<IConfiguration>(configuration);
        collection.AddTestConnections(connections => connections.AddConnection("Registered", _ => new SqliteConnection($"Data Source={file};Pooling=False")));
        using var services = collection.BuildServiceProvider();
        var catalog = new ConnectionCatalog(configuration, TestStubs.Stub<IWebHostEnvironment>((member, _) => member.Name == "get_ContentRootPath" ? root : null), new EphemeralDataProtectionProvider());

        foreach (var connection in new[] { catalog.Openable("Words"), catalog.Inspectable("Words"), services.GetRequiredService<IApplicationConnectionFactory>().CreateConnection("Registered"),
            ApplicationDatabase.RegisterTimeZoneFunction(new SqliteConnection($"Data Source={file};Pooling=False")) })
            using (connection)
            {
                connection.Open();
                Assert.Equal(string.Join("|", Ordered), Scalar(connection, $"SELECT group_concat(WORD, '|') FROM (SELECT WORD FROM WORDS ORDER BY WORD COLLATE {SqliteText.Collation})"));
                Assert.Equal(2L, Scalar(connection, "SELECT COUNT(*) FROM WORDS WHERE appblocks_fold(WORD) LIKE '%' || appblocks_fold('ECOLE') || '%'"));
                Assert.Equal("école|ÉCOLE", Scalar(connection, "SELECT appblocks_lower('École') || '|' || appblocks_upper('École')"));
                Assert.Equal(DBNull.Value, Scalar(connection, "SELECT appblocks_fold(NULL)"));
            }
    }

    [Fact]
    public void A_file_that_indexes_lower_keeps_working_and_cannot_come_to_depend_on_the_added_functions()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("appblocks-sqlite-index-").FullName, "names.db");
        using (var other = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            other.Open();
            Scalar(other, "CREATE TABLE NAMES (ID INTEGER PRIMARY KEY, NAME TEXT); CREATE UNIQUE INDEX NAMES_LOWER ON NAMES (lower(NAME)); INSERT INTO NAMES (NAME) VALUES ('École'), ('Abri')");
        }
        using var connection = ApplicationDatabase.RegisterTimeZoneFunction(new SqliteConnection($"Data Source={file};Pooling=False"));
        connection.Open();
        Assert.Equal("École", Scalar(connection, "SELECT lower('École')"));
        Scalar(connection, "INSERT INTO NAMES (NAME) VALUES ('Édifice')");
        Scalar(connection, "DELETE FROM NAMES WHERE lower(NAME) = lower('ÉCOLE') OR lower(NAME) = lower('École')");
        Assert.Equal("ok", Scalar(connection, "PRAGMA integrity_check"));
        foreach (var function in new[] { SqliteText.FoldFunction, SqliteText.LowerFunction, SqliteText.UpperFunction })
            Assert.Contains("prohibited in index", Assert.Throws<SqliteException>(() => Scalar(connection, $"CREATE INDEX NAMES_X ON NAMES ({function}(NAME))")).Message);
    }

    private static object? Scalar(System.Data.Common.DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
