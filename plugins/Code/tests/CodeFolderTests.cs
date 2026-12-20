using AurorisNet.AppBlocks.Code;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>The C# folder takes only paths that stay below its root, and only .cs files with plain names.</summary>
public sealed class CodeFolderTests : IDisposable
{
    private readonly string root = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("code-folder-").FullName, "AppBlocks", "Code");
    private CodeFolder Folder => new(root);

    public void Dispose()
    {
        // A junction goes first, on its own, so the recursive delete never reaches through it.
        try { if (Directory.Exists(Path.Combine(root, "Linked"))) Directory.Delete(Path.Combine(root, "Linked")); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        try { Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(root))!, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Theory]
    [InlineData("../Escape.cs")]
    [InlineData("Orders/../../Escape.cs")]
    [InlineData("/Rooted.cs")]
    [InlineData("C:/Windows/Rooted.cs")]
    [InlineData("C:Drive.cs")]
    [InlineData("\\\\server\\share\\Unc.cs")]
    [InlineData("Orders//Order.cs")]
    [InlineData("./Order.cs")]
    [InlineData("Orders/")]
    [InlineData(".hidden.cs")]
    [InlineData("Orders/ Leading.cs")]
    [InlineData("Trailing /Order.cs")]
    [InlineData("Order.cs.")]
    [InlineData("Ord*er.cs")]
    [InlineData("Ord?er.cs")]
    [InlineData("Ord|er.cs")]
    [InlineData("Ord\"er.cs")]
    [InlineData("Ord<er>.cs")]
    [InlineData("Ord\ter.cs")]
    [InlineData("Ord\u0001er.cs")]
    [InlineData("CON.cs")]
    [InlineData("nul.cs")]
    [InlineData("Orders/aux/Order.cs")]
    [InlineData("LPT9.backup.cs")]
    [InlineData("Order.cs:stream")]
    [InlineData("Orders\\..\\..\\Escape.cs")]
    [InlineData("Order.txt")]
    [InlineData("Order.CS")]
    [InlineData("")]
    public void A_file_path_outside_the_rules_is_refused(string path)
        => Assert.Throws<CodePathException>(() => Folder.Resolve(path, file: true));

    [Theory]
    [InlineData("Réservations.cs")]
    [InlineData("Order Form.cs")]
    [InlineData("Commandes/Bon de commande.cs")]
    [InlineData("Заказы/Форма.cs")]
    [InlineData("-Draft.cs")]
    public void A_name_in_any_language_or_with_spaces_inside_it_is_taken(string path)
        => Assert.Equal(Path.Combine([root, .. path.Split('/')]), Folder.Resolve(path, file: true));

    [Fact]
    public void A_path_inside_the_root_resolves_with_either_separator()
    {
        Assert.Equal(Path.Combine(root, "Orders", "OrderForm.cs"), Folder.Resolve("Orders\\OrderForm.cs", file: true));
        Assert.Equal("Orders/Lines/Line_1.cs", CodeFolder.Normalize(" Orders/Lines/Line_1.cs ", file: true));
        Assert.Throws<CodePathException>(() => CodeFolder.Normalize("Orders.cs", file: false));
        Assert.Throws<CodePathException>(() => CodeFolder.Normalize(string.Join('/', Enumerable.Repeat("a", CodeFolder.MaxDepth + 1)) + ".cs", file: true));
        Assert.Throws<CodePathException>(() => CodeFolder.Normalize(new string('a', CodeFolder.MaxNameLength) + ".cs", file: true));
    }

    [Fact]
    public async Task The_first_write_creates_the_folder_and_nothing_before_it_does()
    {
        var folder = Folder;
        Assert.False(folder.Exists);
        Assert.Empty(folder.List());
        await Assert.ThrowsAsync<FileNotFoundException>(() => folder.ReadAsync("Missing.cs", default));
        Assert.False(folder.Exists);

        await folder.WriteAsync("Orders/OrderForm.cs", "class OrderForm {}", create: true, default);
        Assert.True(folder.Exists);
        await Assert.ThrowsAsync<CodePathException>(() => folder.WriteAsync("Orders/OrderForm.cs", "", create: true, default));
        await Assert.ThrowsAsync<FileNotFoundException>(() => folder.WriteAsync("Orders/Other.cs", "", create: false, default));
        await Assert.ThrowsAsync<CodePathException>(() => folder.WriteAsync("Big.cs", new string('x', CodeFolder.MaxFileBytes + 1), create: true, default));
        File.WriteAllText(Path.Combine(root, "notes.txt"), "not code");

        Assert.Equal(["Orders", "Orders/OrderForm.cs"], folder.List().Select(e => e.Path));
        Assert.Equal("class OrderForm {}", await folder.ReadAsync("Orders/OrderForm.cs", default));
    }

    [Fact]
    public async Task Rename_and_delete_stay_inside_the_folder()
    {
        var folder = Folder;
        await folder.WriteAsync("Orders/OrderForm.cs", "class OrderForm {}", create: true, default);
        folder.CreateFolder("Archive");
        Assert.Throws<CodePathException>(() => folder.CreateFolder("Archive"));

        folder.Rename("Orders/OrderForm.cs", "Orders/Form.cs");
        folder.Rename("Orders", "Archive/Orders");
        Assert.Throws<CodePathException>(() => folder.Rename("Archive", "Archive/Inner"));
        Assert.Throws<CodePathException>(() => folder.Rename("Archive/Orders/Form.cs", "../Form.cs"));
        Assert.Throws<CodePathException>(() => folder.Rename("Archive/Orders/Form.cs", "Archive/Orders/Form.txt"));
        Assert.Equal(["Archive", "Archive/Orders", "Archive/Orders/Form.cs"], folder.List().Select(e => e.Path));

        // A move never replaces a file that is there, and a missing source is reported as missing.
        await folder.WriteAsync("Archive/Other.cs", "class Other {}", create: true, default);
        Assert.Throws<CodePathException>(() => folder.Rename("Archive/Orders/Form.cs", "Archive/Other.cs"));
        Assert.Throws<CodePathException>(() => folder.Rename("Archive/Orders", "Archive/Other.cs"));
        Assert.Equal("class Other {}", await folder.ReadAsync("Archive/Other.cs", default));
        Assert.Throws<FileNotFoundException>(() => folder.Rename("Archive/Missing.cs", "Archive/Found.cs"));
        Assert.Throws<FileNotFoundException>(() => folder.Rename("Missing", "Found"));
        Assert.Throws<FileNotFoundException>(() => folder.Delete("Archive/Missing.cs"));
        Assert.Throws<FileNotFoundException>(() => folder.Delete("Missing"));

        Assert.Throws<CodePathException>(() => folder.Delete(".."));
        folder.Delete("Archive/Orders/Form.cs");
        folder.Delete("Archive");
        Assert.Empty(folder.List());
        Assert.True(Directory.Exists(root));
    }

    [Fact]
    public async Task The_folder_takes_no_more_files_than_its_limit_and_none_over_its_size()
    {
        var folder = new CodeFolder(root, maxFileBytes: 16, maxFiles: 2);
        await folder.WriteAsync("One.cs", "class One {}", create: true, default);
        await folder.WriteAsync("Two.cs", "class Two {}", create: true, default);
        await Assert.ThrowsAsync<CodePathException>(() => folder.WriteAsync("Three.cs", "class Three {}", create: true, default));
        Assert.False(File.Exists(Path.Combine(root, "Three.cs")));

        // A full folder still saves the files it has.
        await folder.WriteAsync("Two.cs", "class Two { }", create: false, default);
        // The size limit counts bytes, not characters, and holds for a file that grew on disk.
        await Assert.ThrowsAsync<CodePathException>(() => folder.WriteAsync("Two.cs", "// \u00e9\u00e9\u00e9\u00e9\u00e9\u00e9\u00e9", create: false, default));
        Assert.Equal("class Two { }", await folder.ReadAsync("Two.cs", default));
        File.WriteAllText(Path.Combine(root, "One.cs"), "class One { int grown; }");
        await Assert.ThrowsAsync<CodePathException>(() => folder.ReadAsync("One.cs", default));
    }

    // A path has at most MaxDepth names, so the deepest file sits in a folder one name short of that. A copy made on disk can go
    // deeper; the list stops there and says which folder it left unread, and says nothing of a folder that is merely empty.
    [Fact]
    public async Task A_file_deeper_than_the_folder_takes_is_not_listed_and_its_folder_is_named_as_unread()
    {
        var deepest = string.Join('/', Enumerable.Range(1, CodeFolder.MaxDepth - 1).Select(level => "L" + level));
        await Folder.WriteAsync(deepest + "/Deepest.cs", "// as deep as a file goes", create: true, default);
        var below = Directory.CreateDirectory(Path.Combine(root, deepest.Replace('/', Path.DirectorySeparatorChar), "L" + CodeFolder.MaxDepth));
        var scan = Folder.Scan();
        Assert.Contains(scan.Entries, entry => entry.Path == deepest + "/Deepest.cs" && !entry.IsFolder);
        Assert.Contains(scan.Entries, entry => entry.Path == deepest + "/L" + CodeFolder.MaxDepth && entry.IsFolder);
        Assert.Empty(scan.Unread);

        await File.WriteAllTextAsync(Path.Combine(below.FullName, "notes.txt"), "not C#");
        Assert.Empty(Folder.Scan().Unread);
        await File.WriteAllTextAsync(Path.Combine(below.FullName, "TooDeep.cs"), "// copied in on disk");
        Directory.CreateDirectory(Path.Combine(below.FullName, "Deeper", "Still"));
        await File.WriteAllTextAsync(Path.Combine(below.FullName, "Deeper", "Still", "Lost.cs"), "// copied in on disk");
        scan = Folder.Scan();
        Assert.Equal([deepest + "/L" + CodeFolder.MaxDepth], scan.Unread);
        Assert.DoesNotContain(scan.Entries, entry => entry.Path.EndsWith("TooDeep.cs", StringComparison.Ordinal) || entry.Path.Contains("Deeper", StringComparison.Ordinal));
        Assert.Equal(Folder.List().Select(entry => entry.Path), scan.Entries.Select(entry => entry.Path));
        Assert.Throws<CodePathException>(() => Folder.Resolve(deepest + "/L" + CodeFolder.MaxDepth + "/TooDeep.cs", file: true));

        File.Delete(Path.Combine(below.FullName, "TooDeep.cs"));
        Assert.Equal([deepest + "/L" + CodeFolder.MaxDepth], Folder.Scan().Unread);
        Directory.Delete(Path.Combine(below.FullName, "Deeper"), recursive: true);
        Assert.Empty(Folder.Scan().Unread);
    }

    [Fact]
    public async Task A_file_that_is_a_link_is_neither_read_changed_nor_listed()
    {
        var outside = SiteDiagnostics.CreateTempSubdirectory("code-outside-").FullName;
        var secret = Path.Combine(outside, "Secret.cs");
        await File.WriteAllTextAsync(secret, "class Secret {}");
        Directory.CreateDirectory(root);
        var link = Path.Combine(root, "Leak.cs");
        try { File.CreateSymbolicLink(link, secret); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This account cannot create symbolic links: " + error.Message);
        }
        var folder = Folder;
        Assert.Throws<CodePathException>(() => folder.Resolve("Leak.cs", file: true));
        await Assert.ThrowsAsync<CodePathException>(() => folder.ReadAsync("Leak.cs", default));
        await Assert.ThrowsAsync<CodePathException>(() => folder.WriteAsync("Leak.cs", "class Replaced {}", create: false, default));
        await Assert.ThrowsAsync<CodePathException>(() => folder.WriteAsync("Leak.cs", "class Replaced {}", create: true, default));
        Assert.Throws<CodePathException>(() => folder.Rename("Leak.cs", "Moved.cs"));
        Assert.Throws<CodePathException>(() => folder.Delete("Leak.cs"));
        Assert.Empty(folder.List());
        Assert.Equal("class Secret {}", await File.ReadAllTextAsync(secret));
    }

    [Fact]
    public async Task A_link_below_the_root_is_neither_followed_nor_listed()
    {
        var outside = SiteDiagnostics.CreateTempSubdirectory("code-outside-").FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "Secret.cs"), "class Secret {}");
        Directory.CreateDirectory(root);
        var link = Path.Combine(root, "Linked");
        try { Directory.CreateSymbolicLink(link, outside); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A Windows junction needs no privilege, and is a link the folder must refuse just the same.
            if (!OperatingSystem.IsWindows()) Assert.Skip("This account cannot create symbolic links: " + error.Message);
            using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, outside]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            await mklink.WaitForExitAsync();
            if (!Directory.Exists(link)) Assert.Skip("This account can create neither a symbolic link nor a junction: " + error.Message);
        }
        var folder = Folder;
        Assert.Throws<CodePathException>(() => folder.Resolve("Linked/Secret.cs", file: true));
        await Assert.ThrowsAsync<CodePathException>(() => folder.ReadAsync("Linked/Secret.cs", default));
        await Assert.ThrowsAsync<CodePathException>(() => folder.WriteAsync("Linked/New.cs", "", create: true, default));
        Assert.DoesNotContain(folder.List(), entry => entry.Path.StartsWith("Linked", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(outside, "New.cs")));
    }
}
