using System.Text.RegularExpressions;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// 0005 R-071 (the template bullet) and S-6: the packed Sy11a.Templates (see <see cref="TemplatePackage"/>), instantiated in
/// class libraries that consume the packed Sy11a.Analyzers (see <see cref="PackedPolicy"/>), build clean with
/// <c>-warnaserror</c>; the namespace follows the folder <c>dotnet new</c> runs in, and an unrestored project is refused. The
/// shape part (a manifest layer with <c>shapes: [aggregate, value-object]</c>, so that SYA0201 to SYA0204 run over the output)
/// waits for 0005 step 4: until then the manifest schema allows no <c>shapes</c> entry (<c>maxItems: 0</c>, "the pattern
/// catalog has no entry ... yet"), and the consumer keeps the allow-everything manifest.
/// </summary>
public sealed partial class TemplatesEndToEndTests : IClassFixture<TemplatePackage>, IDisposable
{
    private const string RootNamespace = "Acme.Shop";
    private const string AssemblyInfo = "AssemblyInfo.cs";
    // --namespace reaches the files (issue #453). The call runs in the project directory with -o Billing, so the folder
    // binding alone gives the bare RootNamespace; the override is what the gated IDE0130 wants for the Billing folder.
    private const string OverrideNamespace = RootNamespace + ".Billing";

    private readonly PolicyConsumerRepository _repository;
    private readonly string _root;
    private readonly string _project;
    private readonly PackedPolicy _policy;
    private readonly TemplatePackage _templates;

    public TemplatesEndToEndTests(PackedPolicy policy, TemplatePackage templates)
    {
        _policy = policy;
        _templates = templates;
        _repository = new PolicyConsumerRepository(policy, "sy11a-templates-e2e-");
        _root = _repository.Root;
        _project = Path.Combine(_root, "Shop");
        _ = Directory.CreateDirectory(_project);
    }

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task TheTemplates_InAPolicyConsumer_BuildCleanWithWarningsAsErrorsAsync()
    {
        WriteClassLibrary(_project);
        await _policy.RunDotnetAsync(_project, ["restore", "Shop.csproj"], "dotnet restore Shop.csproj", _policy.Environment, TestContext.Current.CancellationToken);

        (int exitCode, string output) = await _policy.TryRunDotnetAsync(_project, ["new", "sy11a-module", "-n", "Money"], "dotnet new sy11a-module -n Money", NewEnvironment(_project), [], TestContext.Current.CancellationToken);
        Assert.True(exitCode is not 0, "sy11a-module without --shape succeeded:" + Environment.NewLine + output);
        Assert.Equal([AssemblyInfo], SourceFiles(_project));

        await NewAsync(_project, "sy11a-module", "--shape", "value-object", "-n", "Money");
        await NewAsync(_project, "sy11a-module", "--shape", "aggregate", "-n", "Order");
        await NewAsync(_project, "sy11a-value-object", "-n", "Price");
        await NewAsync(_project, "sy11a-command", "-n", "PlaceOrder");
        await NewAsync(_project, "sy11a-query", "-n", "GetOrder");
        // A layer in a subfolder gets its namespace from the folder (no --namespace), and its own module.
        await NewAsync(Subfolder(_project, "Custom"), "sy11a-module", "--shape", "aggregate", "-n", "Invoice");
        await NewAsync(_project, "sy11a-command", "-n", "SendInvoice", "-o", "Billing", "--namespace", OverrideNamespace);

        Assert.Equal(
        [
            AssemblyInfo,
            "Billing/SendInvoice.cs",
            "Billing/SendInvoiceHandler.cs",
            "Custom/IAggregateRoot.cs",
            "Custom/Invoice.cs",
            "Custom/InvoiceItem.cs",
            "GetOrder.cs",
            "GetOrderHandler.cs",
            "GetOrderResult.cs",
            "IAggregateRoot.cs",
            "IValueObject.cs",
            "Money.cs",
            "Order.cs",
            "OrderItem.cs",
            "PlaceOrder.cs",
            "PlaceOrderHandler.cs",
            "Price.cs",
        ],
            SourceFiles(_project));
        AssertNamespaces(_project, file => FolderNamespace(file));

        await _policy.RunDotnetAsync(_project, ["build", "Shop.csproj", "-warnaserror"], "dotnet build Shop.csproj -warnaserror", _policy.Environment, TestContext.Current.CancellationToken);
    }

    // Issue #465: folder names that are not identifiers (an invalid character, a part with a leading digit) give the RootNamespace
    // alone, since IDE0130 skips such folders and a name made into an identifier with _ fails CA1707. A dotted folder whose parts are
    // all identifiers keeps its dots, since IDE0130 splits folder names on dots. The gated build says whether the policy accepts both
    // kinds in one project; the type names differ per folder, since the folders that give the RootNamespace share one namespace.
    [Fact]
    public async Task FolderNamesThatAreNotIdentifiers_GiveTheRootNamespaceAsync()
    {
        WriteClassLibrary(_project);
        await _policy.RunDotnetAsync(_project, ["restore", "Shop.csproj"], "dotnet restore Shop.csproj", _policy.Environment, TestContext.Current.CancellationToken);

        await NewAsync(Subfolder(_project, "Foo.Bar/2nd"), "sy11a-command", "-n", "Ping");
        await NewAsync(Subfolder(_project, "Sub-x.y z/1st"), "sy11a-command", "-n", "Pong");
        await NewAsync(Subfolder(_project, "Foo.Bar/Orders"), "sy11a-command", "-n", "Pang");

        Assert.Equal(
        [
            AssemblyInfo,
            "Foo.Bar/2nd/Ping.cs",
            "Foo.Bar/2nd/PingHandler.cs",
            "Foo.Bar/Orders/Pang.cs",
            "Foo.Bar/Orders/PangHandler.cs",
            "Sub-x.y z/1st/Pong.cs",
            "Sub-x.y z/1st/PongHandler.cs",
        ],
            SourceFiles(_project));
        AssertNamespaces(_project, file => file.StartsWith("Foo.Bar/Orders/", StringComparison.Ordinal) ? RootNamespace + ".Foo.Bar.Orders" : RootNamespace);

        await _policy.RunDotnetAsync(_project, ["build", "Shop.csproj", "-warnaserror"], "dotnet build Shop.csproj -warnaserror", _policy.Environment, TestContext.Current.CancellationToken);
    }

    // Issue #466: without -n an item template takes its defaultName (preferDefaultName), not the name of the folder it runs in,
    // and the default names pass the gate.
    [Fact]
    public async Task WithoutAName_TheTemplateUsesItsDefaultNameAsync()
    {
        WriteClassLibrary(_project);
        await _policy.RunDotnetAsync(_project, ["restore", "Shop.csproj"], "dotnet restore Shop.csproj", _policy.Environment, TestContext.Current.CancellationToken);

        await NewAsync(Subfolder(_project, "Billing"), "sy11a-command");

        Assert.Equal([AssemblyInfo, "Billing/Command.cs", "Billing/CommandHandler.cs"], SourceFiles(_project));
        AssertNamespaces(_project, _ => RootNamespace + ".Billing");

        await _policy.RunDotnetAsync(_project, ["build", "Shop.csproj", "-warnaserror"], "dotnet build Shop.csproj -warnaserror", _policy.Environment, TestContext.Current.CancellationToken);
    }

    // cmd.exe and PowerShell set no PWD: the folder part is then empty and the namespace is the RootNamespace alone.
    [Fact]
    public async Task WithoutPwd_TheNamespaceIsTheRootNamespaceAsync()
    {
        WriteClassLibrary(_project);
        await _policy.RunDotnetAsync(_project, ["restore", "Shop.csproj"], "dotnet restore Shop.csproj", _policy.Environment, TestContext.Current.CancellationToken);

        string plain = Subfolder(_project, "Plain");
        (int exitCode, string output) = await _policy.TryRunDotnetAsync(plain, ["new", "sy11a-command", "-n", "Ping"], "dotnet new sy11a-command -n Ping", NewEnvironment(plain), ["PWD"], TestContext.Current.CancellationToken);

        Assert.True(exitCode is 0, "dotnet new sy11a-command without PWD failed:" + Environment.NewLine + output);
        Assert.Equal([AssemblyInfo, "Plain/Ping.cs", "Plain/PingHandler.cs"], SourceFiles(_project));
        AssertNamespaces(_project, _ => RootNamespace);
    }

    // The msbuild bindings read only a restored project; the project-capability constraint refuses one that is not.
    [Fact]
    public async Task InAnUnrestoredProject_DotnetNewRefusesAndWritesNothingAsync()
    {
        WriteClassLibrary(_project);

        (int exitCode, string output) = await _policy.TryRunDotnetAsync(_project, ["new", "sy11a-command", "-n", "Ping"], "dotnet new sy11a-command -n Ping", NewEnvironment(_project), [], TestContext.Current.CancellationToken);

        Assert.True(exitCode is not 0, "dotnet new sy11a-command in an unrestored project succeeded:" + Environment.NewLine + output);
        Assert.Contains("not restored", output, StringComparison.Ordinal);
        Assert.Equal([AssemblyInfo], SourceFiles(_project));
    }

    // Each template alone passes the gate: one project per template, so a template's output cannot lean on a type another
    // template emitted (the consumer above mixes them all). The projects share one repository and one restore and build of a
    // solution, which costs about what a single consumer does, instead of one packed-policy consumer each.
    [Fact]
    public async Task EachTemplateAlone_BuildsCleanWithWarningsAsErrorsAsync()
    {
        (string Project, string[] Arguments, string[] Files)[] cases =
        [
            ("ValueObjects", ["sy11a-module", "--shape", "value-object", "-n", "Money"], [AssemblyInfo, "IValueObject.cs", "Money.cs"]),
            ("Aggregates", ["sy11a-module", "--shape", "aggregate", "-n", "Order"], [AssemblyInfo, "IAggregateRoot.cs", "Order.cs", "OrderItem.cs"]),
            ("Commands", ["sy11a-command", "-n", "PlaceOrder"], [AssemblyInfo, "PlaceOrder.cs", "PlaceOrderHandler.cs"]),
            ("Queries", ["sy11a-query", "-n", "GetOrder"], [AssemblyInfo, "GetOrder.cs", "GetOrderHandler.cs", "GetOrderResult.cs"]),
        ];
        foreach ((string project, _, _) in cases)
        {
            WriteClassLibrary(Path.Combine(_root, project));
        }

        await File.WriteAllTextAsync(
            Path.Combine(_root, "Templates.slnx"),
            "<Solution>" + string.Concat(cases.Select(c => $"<Project Path=\"{c.Project}/{c.Project}.csproj\" />")) + "</Solution>",
            TestContext.Current.CancellationToken);
        await _policy.RunDotnetAsync(_root, ["restore", "Templates.slnx"], "dotnet restore Templates.slnx", _policy.Environment, TestContext.Current.CancellationToken);

        foreach ((string project, string[] arguments, string[] files) in cases)
        {
            string directory = Path.Combine(_root, project);
            await NewAsync(directory, arguments);
            Assert.Equal(files, SourceFiles(directory));
            AssertNamespaces(directory, _ => RootNamespace);
        }

        await _policy.RunDotnetAsync(_root, ["build", "Templates.slnx", "-warnaserror"], "dotnet build Templates.slnx -warnaserror", _policy.Environment, TestContext.Current.CancellationToken);
    }

    // dotnet new in `directory`, with PWD set to it: the namespace binding reads PWD, and the test must not depend on the PWD
    // the test host inherited.
    private async Task NewAsync(string directory, params string[] arguments)
    {
        (int exitCode, string output) = await _policy.TryRunDotnetAsync(directory, ["new", .. arguments], "dotnet new " + string.Join(' ', arguments), NewEnvironment(directory), [], TestContext.Current.CancellationToken);
        Assert.True(exitCode is 0, "dotnet new " + string.Join(' ', arguments) + " in " + directory + " failed:" + Environment.NewLine + output);
    }

    // The environment of `dotnet new` in `directory`: the templates' environment with PWD set to the directory.
    private Dictionary<string, string> NewEnvironment(string directory)
        => new(_templates.Environment, StringComparer.Ordinal) { ["PWD"] = directory };

    private static string Subfolder(string project, string name)
    {
        string directory = Path.Combine(project, name);
        _ = Directory.CreateDirectory(directory);
        return directory;
    }

    // A class library the way `dotnet new classlib` makes one (implicit usings, nullable), with a RootNamespace that differs
    // from the project name, so the namespace the templates emit can only come from the RootNamespace binding.
    private static void WriteClassLibrary(string directory)
    {
        _ = Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, Path.GetFileName(directory) + ".csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <RootNamespace>{RootNamespace}</RootNamespace>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(directory, AssemblyInfo), "[assembly: CLSCompliant(false)]\n");
    }

    // The namespace IDE0130 wants for a file: the RootNamespace plus the file's folder relative to the project.
    private static string FolderNamespace(string relativePath)
    {
        int slash = relativePath.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? RootNamespace : RootNamespace + "." + relativePath[..slash].Replace('/', '.');
    }

    private static string[] SourceFiles(string project)
    {
        string bin = Path.Combine(project, "bin") + Path.DirectorySeparatorChar;
        string obj = Path.Combine(project, "obj") + Path.DirectorySeparatorChar;
        return
        [
            .. Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.StartsWith(bin, StringComparison.Ordinal) && !f.StartsWith(obj, StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(project, f).Replace(Path.DirectorySeparatorChar, '/'))
                .Order(StringComparer.Ordinal),
        ];
    }

    // Every emitted file (all but AssemblyInfo.cs) sits in the namespace `expected` gives for it.
    private static void AssertNamespaces(string project, Func<string, string> expected)
    {
        foreach (string file in SourceFiles(project).Where(f => f is not AssemblyInfo))
        {
            Assert.Equal((file, expected(file)), (file, FileScopedNamespace(project, file)));
        }
    }

    private static string FileScopedNamespace(string project, string relativePath)
    {
        string text = File.ReadAllText(Path.Combine(project, relativePath));
        Match match = FileScopedNamespaceRegex.Match(text);
        Assert.True(match.Success, relativePath + " has no file-scoped namespace:" + Environment.NewLine + text);
        return match.Groups["name"].Value;
    }

    [GeneratedRegex(@"^namespace (?<name>[A-Za-z_][A-Za-z0-9_.]*);", RegexOptions.Multiline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex FileScopedNamespaceRegex { get; }
}
