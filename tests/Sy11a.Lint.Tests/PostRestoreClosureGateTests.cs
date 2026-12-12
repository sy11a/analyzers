using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The closure gate between the restore and the sandboxed build (decision 0009): it hashes every trusted analyzer file of
/// the policy's packages against the embedded closure and turns a mismatch into the SY-TRUST problem that stops the run
/// before any build. Since M-3 (#962 review) it hashes the run's EFFECTIVE packages root: when the restore's .nuget
/// throwaway covered the host's root, the files the restore wrote live in the throwaway and the real root is empty of them
/// by construction, so the host's root alone would answer about packages that are not there. Since #962's delta it refuses
/// a LINK on the path from the restore's throwaway root down to that effective root, and it refuses it FIRST, before it
/// hashes anything: the hashes are read THROUGH that path, and the build's identity read-only bind protects the link, not
/// its target. Every part of that path has its own row below - the throwaway root itself, the `.nuget` part, the
/// `packages` part, a dangling link and an effective root outside the throwaway - because each of them is a place the walk
/// has to refuse. The rows below need the restore's $HOME plan (the environment is process-wide, so the class runs alone).
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
public sealed class PostRestoreClosureGateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-closuregate-").FullName;

    // The fixture $HOME the restore's $HOME plan is prepared against, and the run directory the throwaway tree lives under.
    private readonly string _home;

    private readonly string _runDirectory;

    public PostRestoreClosureGateTests()
    {
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        _runDirectory = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // The gate hashes the run's effective packages root: a file the closure does not name, under the effective root, is
    // refused (SY-TRUST) - the run stops before the sandboxed build.
    [Fact]
    public void TheGate_HashesTheRunsEffectivePackagesRoot()
    {
        PolicyPackage package = FirstPolicyPackage();
        string effective = Directory.CreateDirectory(Path.Combine(_root, "effective")).FullName;
        string planted = PlantAPlantedFile(effective, package);

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(hostRoot: Path.Combine(_root, "host"), effectiveRoot: effective));

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("not in the embedded set", problem.Message, StringComparison.Ordinal);
        Assert.Contains(planted, problem.Message, StringComparison.Ordinal);
    }

    // The host's root is not what the gate hashes: a planted file there is invisible to the gate when the run's effective
    // root is elsewhere - the packages the restore wrote are the ones the gate is about.
    [Fact]
    public void TheGate_IgnoresTheHostPackagesRootWhenTheEffectiveRootIsElsewhere()
    {
        PolicyPackage package = FirstPolicyPackage();
        string host = Directory.CreateDirectory(Path.Combine(_root, "host")).FullName;
        string effective = Directory.CreateDirectory(Path.Combine(_root, "effective")).FullName;
        _ = PlantAPlantedFile(host, package);

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(hostRoot: host, effectiveRoot: effective));

        Assert.Null(problem);
    }

    // The warm case: the two roots are the same path, so the gate hashes the host's root exactly as it did before #962.
    [Fact]
    public void TheGate_HashesTheHostPackagesRootWhenThereIsNoEffectiveRootOfItsOwn()
    {
        PolicyPackage package = FirstPolicyPackage();
        string host = Directory.CreateDirectory(Path.Combine(_root, "host")).FullName;
        string planted = PlantAPlantedFile(host, package);

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(hostRoot: host, effectiveRoot: host));

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(planted, problem.Message, StringComparison.Ordinal);
    }

    // #962 delta (the MAJOR): in the covering case the run's effective packages root is made BY THE RESTORE inside its
    // writable throwaway, so a repository target can make the `packages` part a link to a directory writable from both
    // sandboxes (the repository's obj). The good files then pass every hash, and in the build the identity read-only bind
    // of the throwaway root protects only the LINK, not its target: a target running before Csc swaps the DLL and puts it
    // back, past this gate. The gate refuses FIRST, before it hashes anything, and names the linked component at both of
    // its spellings - the throwaway's, which the walk is on, and the $HOME's, which the build sandbox mounts it at.
    [Fact]
    public void TheGate_RefusesALinkOnThePathDownToTheEffectivePackagesRoot()
    {
        RequireLinux();
        PolicyPackage package = FirstPolicyPackage();
        string packages = Path.Combine(_home, ".nuget", "packages");
        RestoreHome home = Prepare(packages);
        Assert.NotNull(home.EffectivePackagesRoot);
        string effective = home.EffectivePackagesRoot!;

        // The repository's target makes the `packages` part of the throwaway a link to a directory writable from both
        // sandboxes, and puts a file the closure does not name in it: a plain walk of the effective root would follow the
        // link and find it.
        string target = Directory.CreateDirectory(Path.Combine(_root, "shared-target")).FullName;
        string planted = PlantAPlantedFile(target, package);
        _ = Directory.CreateSymbolicLink(effective, target);

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(packages, effective), home);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("through the link", problem.Message, StringComparison.Ordinal);
        Assert.Contains(effective, problem.Message, StringComparison.Ordinal);
        Assert.Contains(home.ThrowawayRoot!, problem.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_home, ".nuget", "packages"), problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not in the embedded set", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(planted, problem.Message, StringComparison.Ordinal);
    }

    // #962 delta-3 (minor 1): the walk starts AT the throwaway root - the one directory the build's identity bind closes,
    // and so the restore's first swap opportunity - so a link THERE is refused as well: the walk meets it at its very first
    // step, names it at both of its spellings (the throwaway's own path and the $HOME it stands for) and stops the run
    // before anything is hashed.
    [Fact]
    public void TheGate_RefusesALinkAtTheThrowawayRoot()
    {
        RequireLinux();
        PolicyPackage package = FirstPolicyPackage();
        string packages = Path.Combine(_home, ".nuget", "packages");
        RestoreHome home = Prepare(packages);
        Assert.NotNull(home.ThrowawayRoot);
        string throwaway = home.ThrowawayRoot!;
        string effective = home.EffectivePackagesRoot!;

        // The throwaway root itself is a link to a tree that holds the packages, and the file the closure does not name
        // sits in it: a walk that followed the link would find it.
        string target = Directory.CreateDirectory(Path.Combine(_root, "shared-target")).FullName;
        string planted = PlantAPlantedFile(Directory.CreateDirectory(Path.Combine(target, ".nuget", "packages")).FullName, package);
        Directory.Delete(throwaway, recursive: true);
        _ = Directory.CreateSymbolicLink(throwaway, target);

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(packages, effective), home);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("through the link", problem.Message, StringComparison.Ordinal);
        Assert.Contains(effective, problem.Message, StringComparison.Ordinal);
        Assert.Contains(throwaway, problem.Message, StringComparison.Ordinal);
        Assert.Contains(_home, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not in the embedded set", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(planted, problem.Message, StringComparison.Ordinal);
    }

    // #962 delta-3 (minor 1): the `.nuget` part of the path is a link too - the restore's own packages tree, one step
    // below the throwaway root - so the walk refuses it at the second step and names the part at both of its spellings:
    // the throwaway's `<throwaway>/.nuget` and the $HOME's `<$HOME>/.nuget`, the one the build sandbox mounts the
    // throwaway at.
    [Fact]
    public void TheGate_RefusesALinkAtTheNuGetPartOfTheThrowaway()
    {
        RequireLinux();
        PolicyPackage package = FirstPolicyPackage();
        string packages = Path.Combine(_home, ".nuget", "packages");
        RestoreHome home = Prepare(packages);
        Assert.NotNull(home.ThrowawayRoot);
        string throwaway = home.ThrowawayRoot!;
        string effective = home.EffectivePackagesRoot!;

        // The `.nuget` part of the throwaway is a link to a tree that holds the packages, and the file the closure does
        // not name sits in it: a walk that followed the link would find it.
        string target = Directory.CreateDirectory(Path.Combine(_root, "shared-target")).FullName;
        string planted = PlantAPlantedFile(Directory.CreateDirectory(Path.Combine(target, "packages")).FullName, package);
        string nuget = Path.Combine(throwaway, ".nuget");
        Directory.Delete(nuget, recursive: true);
        _ = Directory.CreateSymbolicLink(nuget, target);

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(packages, effective), home);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("through the link", problem.Message, StringComparison.Ordinal);
        Assert.Contains(effective, problem.Message, StringComparison.Ordinal);
        Assert.Contains(throwaway, problem.Message, StringComparison.Ordinal);
        Assert.Contains(nuget, problem.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_home, ".nuget"), problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not in the embedded set", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(planted, problem.Message, StringComparison.Ordinal);
    }

    // #962 delta-3 (minor 1): a DANGLING link on the path - a link whose target is not there - is a link all the same:
    // the walk refuses it instead of walking past a part it cannot vouch for, and the run stops before it hashes through
    // a path it could not read.
    [Fact]
    public void TheGate_RefusesADanglingLinkOnThePath()
    {
        RequireLinux();
        string packages = Path.Combine(_home, ".nuget", "packages");
        RestoreHome home = Prepare(packages);
        Assert.NotNull(home.ThrowawayRoot);
        string effective = home.EffectivePackagesRoot!;

        // The `packages` part of the throwaway is a link to a target that does not exist: nothing can be read through it,
        // and nothing below it can be vouched for.
        _ = Directory.CreateSymbolicLink(effective, Path.Combine(_root, "does-not-exist"));

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(packages, effective), home);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("through the link", problem.Message, StringComparison.Ordinal);
        Assert.Contains(effective, problem.Message, StringComparison.Ordinal);
        Assert.Contains(home.ThrowawayRoot!, problem.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_home, ".nuget", "packages"), problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not in the embedded set", problem.Message, StringComparison.Ordinal);
    }

    // #962 delta-3 (minor 1): an effective root that does not lie under the throwaway root cannot be walked at all - the
    // path down to it is not the path the identity bind closes - so the gate stops rather than hash through a path it
    // cannot read.
    [Fact]
    public void TheGate_RefusesAnEffectiveRootOutsideTheThrowawayRoot()
    {
        RequireLinux();
        string packages = Path.Combine(_home, ".nuget", "packages");
        RestoreHome home = Prepare(packages);
        Assert.NotNull(home.ThrowawayRoot);
        string throwaway = home.ThrowawayRoot;

        // The run's effective packages root is somewhere else entirely: the walk starts at the throwaway root, and the
        // effective root is not under it.
        string outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        RestoreHome moved = home with { EffectivePackagesRoot = outside };

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(packages, outside), moved);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("does not lie under the throwaway root", problem.Message, StringComparison.Ordinal);
        Assert.Contains(outside, problem.Message, StringComparison.Ordinal);
        Assert.Contains(throwaway, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not in the embedded set", problem.Message, StringComparison.Ordinal);
    }

    // The control: the same throwaway with a REAL `packages` directory - the shape the restore really makes - passes as
    // before: the gate hashes the effective root, finds nothing the closure does not name, and lets the run go on.
    [Fact]
    public void TheGate_PassesWhenTheCoveringPackagesRootIsARealDirectory()
    {
        RequireLinux();
        string packages = Path.Combine(_home, ".nuget", "packages");
        RestoreHome home = Prepare(packages);
        Assert.NotNull(home.EffectivePackagesRoot);
        string effective = home.EffectivePackagesRoot;
        _ = Directory.CreateDirectory(effective);

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(packages, effective), home);

        Assert.Null(problem);
    }

    // #1417, the Opus review's MAJOR, in the covering case: the .nuget throwaway is the run's effective packages root, and a
    // listed buildTransitive file the restore wrote there gets a second name outside the throwaway, on the same file system.
    // The path down to the effective root is real and the bytes are the listed ones, so only the link count tells: the
    // closure check refuses the file before it hashes it, naming the count, the package directory and the clear command.
    [Fact]
    public void TheGate_RefusesAListedBuildTransitiveFileWithASecondNameInTheThrowaway()
    {
        RequireLinux();
        string packages = Path.Combine(_home, ".nuget", "packages");
        RestoreHome home = Prepare(packages);
        string effective = Assert.IsType<string>(home.EffectivePackagesRoot);
        SecondNamePackage package = SecondNamePackage.Write(effective);
        Assert.Null(PostRestoreClosureCheck.VerifyEffectiveRootIsReal(home));
        Assert.Null(PostRestoreClosureCheck.Verify(package.Closure, effective, selfPolicy: false));
        string outside = Directory.CreateDirectory(Path.Combine(_root, "outside-the-throwaway")).FullName;
        _ = File.CreateHardLink(Path.Combine(outside, "hl.props"), package.BuildTransitive);

        ToolProblem problem = Assert.IsType<ToolProblem>(PostRestoreClosureCheck.Verify(package.Closure, effective, selfPolicy: false));

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.StartsWith("1 policy-closure file(s)", problem.Message, StringComparison.Ordinal);
        Assert.Contains($"file {SecondNamePackage.Id} {SecondNamePackage.Version} {SecondNamePackage.BuildTransitiveRelative} has 2 hard links", problem.Message, StringComparison.Ordinal);
        Assert.Contains("#1417", problem.Message, StringComparison.Ordinal);
        Assert.Contains(package.PackageDirectory, problem.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet nuget locals global-packages --clear", problem.Message, StringComparison.Ordinal);
    }

    // The same link read the way a HOST-configured root is read - no throwaway plan, so the gate walks nothing and the
    // host-configured-root shape keeps today's behaviour exactly: the closure check hashes through the link as it always
    // did and reports what it finds there.
    [Fact]
    public void TheGate_KeepsTodaysBehaviourForTheHostConfiguredRootShape()
    {
        PolicyPackage package = FirstPolicyPackage();
        string throwaway = Path.Combine(_root, "restore-home");
        string link = Path.Combine(throwaway, ".nuget", "packages");
        _ = Directory.CreateDirectory(Path.Combine(throwaway, ".nuget"));
        string target = Directory.CreateDirectory(Path.Combine(_root, "shared-target")).FullName;
        string planted = PlantAPlantedFile(target, package);
        _ = Directory.CreateSymbolicLink(link, target);

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(Path.Combine(_root, "host"), link));

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("not in the embedded set", problem.Message, StringComparison.Ordinal);
        Assert.Contains(planted, problem.Message, StringComparison.Ordinal);
    }

    // The gate's own fail-closed shape: a plan that carries the effective packages root but not the throwaway root cannot
    // be walked - the path down to the effective root is unknown - so the gate stops rather than hash through a path it
    // cannot read.
    [Fact]
    public void TheGate_RefusesAnEffectiveRootWithoutItsThrowawayRoot()
    {
        string effective = Path.Combine(_root, "restore-home", ".nuget", "packages");
        RestoreHome home = new(Home: _home, ThrowawayBinds: [], PackagesThrowaway: null, EffectivePackagesRoot: effective, ThrowawayRoot: null);

        ToolProblem? problem = PostRestoreClosureGate.Verify(Request(Path.Combine(_root, "host"), effective), home);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(effective, problem.Message, StringComparison.Ordinal);
        Assert.Contains("without the throwaway root", problem.Message, StringComparison.Ordinal);
    }

    // One policy package of the embedded closure, and the file the closure does not name under its package directory:
    // the analyzers/ folder of the package, where a planted DLL would sit next to the listed ones.
    private static PolicyPackage FirstPolicyPackage()
    {
        PolicyClosure? closure = PolicyClosure.ReadFromAssembly(typeof(TrustRoots).Assembly);
        Assert.NotNull(closure);
        Assert.NotEmpty(closure.Packages);
        return closure.Packages[0];
    }

    // The planted file under the given packages root, named the way the closure names it (the package-relative path with
    // the '/' spelling), which is how the refusal names it. The name sorts before the closure's own entries ("0" before
    // "d"), because the refusal lists at most five mismatches, sorted.
    private static string PlantAPlantedFile(string packagesRoot, PolicyPackage package)
    {
        string directory = Path.Combine(
            packagesRoot,
            package.Id.ToLowerInvariant(),
            package.Version.ToLowerInvariant(),
            "analyzers");
        _ = Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "0-planted.dll"), "planted");

        // A completed restore ends with .nupkg.metadata (#611); a folder without it is reported as one incomplete line.
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(directory)!, ".nupkg.metadata"), "{}");
        return "analyzers/0-planted.dll";
    }

    // The request the gate reads: a 0001 run (no policy), valid trust roots, and the effective packages root of the run.
    private BuildRequest Request(string hostRoot, string effectiveRoot)
    {
        string repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string dotnet = RealPackages.RealDotnet();
        TrustRoots trust = new(hostRoot, Path.GetDirectoryName(dotnet) ?? dotnet, sdkVersion: null, repository);
        return BuildRequestBuilder.Full(repository, dotnet, trust.WithEffectivePackagesRoot(effectiveRoot));
    }

    // The restore's $HOME plan for the covering case: the run's packages root is the default one under the fixture $HOME and
    // the .nuget path is cold, so the throwaway covers that root and the run's effective packages root is the throwaway's
    // spelling of it - exactly what the stage hands the gate.
    private RestoreHome Prepare(string packagesRoot)
    {
        using EnvironmentScope scope = new(("HOME", _home));
        return RestoreHomeBinds.Prepare(PrepareRequest(packagesRoot), _runDirectory);
    }

    // The request the plan is prepared for: the run's packages root under the fixture $HOME, so the .nuget throwaway covers
    // it.
    private BuildRequest PrepareRequest(string packagesRoot)
    {
        string repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string dotnet = RealPackages.RealDotnet();
        TrustRoots trust = new(packagesRoot, Path.GetDirectoryName(dotnet) ?? dotnet, sdkVersion: null, repository);
        return BuildRequestBuilder.Full(repository, dotnet, trust);
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the restore sandbox's $HOME plan is Linux only");
}
