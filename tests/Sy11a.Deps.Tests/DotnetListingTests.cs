using System.Diagnostics;
using System.Globalization;
using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The platform listing (0011 R-060) against a temp root that holds a fake executable <c>dotnet</c> shell script: what it
/// parses, every way it refuses (<see cref="PlatformUnreadableException"/> naming the command), and the child it starts
/// (no <c>DOTNET_*</c>/<c>COREHOST_*</c> variable, the root as working directory). The tests change the environment of
/// this process, so they share the collection that nothing runs beside. They need a POSIX shell.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class DotnetListingTests
{
    private static readonly TimeSpan _generous = TimeSpan.FromSeconds(30);

    private const string SkipReason = "the fake dotnet is a POSIX shell script";

    private static string Prints(params string[] lines)
        => "printf '%s\\n' " + string.Join(' ', lines.Select(line => "\"" + line + "\""));

    /// <summary>
    /// Writes <c>dotnet</c> under the root: <paramref name="runtimes"/> and <paramref name="sdks"/> are shell snippets for
    /// the two listing arguments. Every call appends its arguments to <c>dotnet.args</c>.
    /// </summary>
    private static string FakeRoot(TempRepository directory, string runtimes, string sdks, string name = "root")
    {
        string root = Path.Combine(directory.SideDirectory, name);
        _ = Directory.CreateDirectory(root);
        string script = "#!/bin/sh\n"
            + "printf '%s\\n' \"$*\" >> \"$0.args\"\n"
            + "[ -f ./dotnet ] && echo yes > \"$0.cwd\"\n"
            + "env | sort > \"$0.env\"\n"
            + "case \"$1\" in\n"
            + "--list-runtimes)\n" + runtimes + "\n;;\n"
            + "--list-sdks)\n" + sdks + "\n;;\n"
            + "esac\n";
        string path = Path.Combine(root, "dotnet");
        File.WriteAllText(path, script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return root;
    }

    private static void RequirePosixShell() => Assert.SkipUnless(!OperatingSystem.IsWindows(), SkipReason);

    /// <summary>
    /// <see cref="FakeRoot"/> under <paramref name="name"/> of the side directory, the listings built from the root they
    /// will sit in. Returns the root.
    /// </summary>
    private static string FakeRootAt(TempRepository directory, Func<string, string> runtimes, Func<string, string> sdks, string name = "root")
    {
        string root = Path.Combine(directory.SideDirectory, name);
        _ = FakeRoot(directory, runtimes(root), sdks(root), name);
        return root;
    }

    /// <summary>
    /// Reads a fake root that refuses to list, and returns what the read threw.
    /// </summary>
    private static PlatformUnreadableException UnreadableWith(out string root, Func<string, string> runtimes, Func<string, string> sdks)
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        root = FakeRootAt(directory, runtimes, sdks);
        return Unreadable(root);
    }

    private static string Good(string root)
    {
        return Prints(
            $"Microsoft.NETCore.App 10.0.6 [{root}/shared/Microsoft.NETCore.App]",
            $"Microsoft.AspNetCore.App 10.0.6 [{root}/shared/Microsoft.AspNetCore.App]");
    }

    private static string GoodSdks(string root) => Prints($"10.0.106 [{root}/sdk]");

    private static PlatformUnreadableException Unreadable(string root)
        => Assert.Throws<PlatformUnreadableException>(() => DotnetListing.Read(root, _generous));

    // ---- what parses

    [Fact]
    public void Well_formed_runtimes_and_SDKs_parse_with_their_directories_under_the_root()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Good(r), r => GoodSdks(r));

        PlatformListing listing = DotnetListing.Read(root, _generous);

        Assert.Equal(root, listing.Root);
        Assert.Equal(
            [
                new InstalledFramework("Microsoft.NETCore.App", "10.0.6", Path.Combine(root, "shared", "Microsoft.NETCore.App", "10.0.6")),
                new InstalledFramework("Microsoft.AspNetCore.App", "10.0.6", Path.Combine(root, "shared", "Microsoft.AspNetCore.App", "10.0.6")),
            ],
            listing.Frameworks);
        Assert.Equal([new InstalledSdk("10.0.106", Path.Combine(root, "sdk", "10.0.106"))], listing.Sdks);
    }

    [Fact]
    public void A_root_with_a_space_in_its_path_parses_the_bracketed_directory_whole()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Good(r), r => GoodSdks(r), "dot net root");

        PlatformListing listing = DotnetListing.Read(root, _generous);

        Assert.Equal(Path.Combine(root, "shared", "Microsoft.NETCore.App", "10.0.6"), listing.Frameworks[0].Directory);
        Assert.Equal(Path.Combine(root, "sdk", "10.0.106"), listing.Sdks[0].Directory);
    }

    [Fact]
    public void The_listing_commands_run_in_that_order_by_the_full_path_of_the_roots_dotnet()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Good(r), r => GoodSdks(r));

        _ = DotnetListing.Read(root, _generous);

        Assert.Equal(["--list-runtimes", "--list-sdks"], File.ReadAllLines(Path.Combine(root, "dotnet.args")));
    }

    [Fact]
    public void The_child_runs_with_the_root_as_its_working_directory()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Good(r), r => GoodSdks(r));

        _ = DotnetListing.Read(root, _generous);

        Assert.Equal("yes", File.ReadAllText(Path.Combine(root, "dotnet.cwd")).Trim());
    }

    [Fact]
    public void DOTNET_and_COREHOST_variables_of_the_parent_do_not_reach_the_child()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Good(r), r => GoodSdks(r));
        string[] names = ["DOTNET_ROOT", "DOTNET_SY11A_PROBE", "DOTNET_CLI_HOME", "COREHOST_TRACE", "SY11A_KEEP_PROBE"];
        Dictionary<string, string?> before = names.ToDictionary(n => n, n => Environment.GetEnvironmentVariable(n), StringComparer.Ordinal);
        try
        {
            foreach (string name in names)
            {
                Environment.SetEnvironmentVariable(name, "/elsewhere");
            }

            _ = DotnetListing.Read(root, _generous);
        }
        finally
        {
            foreach ((string name, string? value) in before)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        string[] seen = File.ReadAllLines(Path.Combine(root, "dotnet.env"));
        string[] planted = ["DOTNET_ROOT=", "DOTNET_SY11A_PROBE=", "DOTNET_CLI_HOME="];
        Assert.All(planted, word => Assert.DoesNotContain(seen, line => line.StartsWith(word, StringComparison.Ordinal)));
        Assert.DoesNotContain(seen, line => line.StartsWith("COREHOST_", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, line => line.StartsWith("SY11A_KEEP_PROBE=", StringComparison.Ordinal));
    }

    [Fact]
    public void The_interpreter_class_of_the_parent_does_not_reach_the_child()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Good(r), r => GoodSdks(r));
        string[] names = ["LD_PRELOAD", "CORECLR_PROFILER_PATH", "CORECLR_ENABLE_PROFILING", "BASH_ENV", "SY11A_KEEP_PROBE"];
        Dictionary<string, string?> before = names.ToDictionary(n => n, n => Environment.GetEnvironmentVariable(n), StringComparer.Ordinal);
        try
        {
            foreach (string name in names)
            {
                Environment.SetEnvironmentVariable(name, "/elsewhere");
            }

            _ = DotnetListing.Read(root, _generous);
        }
        finally
        {
            foreach ((string name, string? value) in before)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        string[] seen = File.ReadAllLines(Path.Combine(root, "dotnet.env"));
        Assert.DoesNotContain(seen, line => line.StartsWith("LD_PRELOAD=", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, line => line.StartsWith("CORECLR_", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, line => line.StartsWith("BASH_ENV=", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, line => line.StartsWith("SY11A_KEEP_PROBE=", StringComparison.Ordinal));
    }

    // #1246 slice D: the listing child takes the gate's environment allowlist - the words the old DOTNET_/COREHOST_ and
    // interpreter strips never knew do not reach it, its PATH is the allowlisted one, the allow-listed words stay.
    private static string[] SeenByTheChildWith(Dictionary<string, string> planted)
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Good(r), r => GoodSdks(r));
        Dictionary<string, string?> before = planted.Keys.ToDictionary(n => n, n => Environment.GetEnvironmentVariable(n), StringComparer.Ordinal);
        try
        {
            foreach ((string name, string value) in planted)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            _ = DotnetListing.Read(root, _generous);
        }
        finally
        {
            foreach ((string name, string? value) in before)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        return File.ReadAllLines(Path.Combine(root, "dotnet.env"));
    }

    [Fact]
    public void The_msbuild_redirections_and_dotnet_root_of_the_parent_do_not_reach_the_child()
    {
        RequirePosixShell();
        Dictionary<string, string> planted = new(StringComparer.Ordinal)
        {
            ["MSBuildExtensionsPath"] = "/elsewhere",
            ["MSBuildSDKsPath"] = "/elsewhere",
            ["DOTNET_ROOT"] = "/elsewhere",
        };

        string[] seen = SeenByTheChildWith(planted);

        Assert.DoesNotContain(seen, line => line.StartsWith("MSBuildExtensionsPath=", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, line => line.StartsWith("MSBuildSDKsPath=", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, line => line.StartsWith("DOTNET_ROOT=", StringComparison.Ordinal));
    }

    [Fact]
    public void The_path_of_the_child_is_the_allowlisted_one_with_the_root_and_no_foreign_host_entry()
    {
        RequirePosixShell();
        string hostPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        Dictionary<string, string> planted = new(StringComparer.Ordinal) { ["PATH"] = "/tmp/fake-bin-planted-by-the-test:" + hostPath };
        string[] seen = SeenByTheChildWith(planted);

        string path = seen.Single(line => line.StartsWith("PATH=", StringComparison.Ordinal))["PATH=".Length..];
        string[] entries = path.Split(':');
        Assert.DoesNotContain("/tmp/fake-bin-planted-by-the-test", entries, StringComparer.Ordinal);
        Assert.Equal(["/usr/bin", "/bin"], entries[1..]);
        Assert.EndsWith("/root", entries[0], StringComparison.Ordinal);
    }

    [Fact]
    public void The_allow_listed_variables_of_the_parent_still_reach_the_child()
    {
        RequirePosixShell();
        Dictionary<string, string> planted = new(StringComparer.Ordinal)
        {
            ["NUGET_PACKAGES"] = "/host/packages",
            ["HTTPS_PROXY"] = "http://proxy.invalid:3128",
        };

        string[] seen = SeenByTheChildWith(planted);

        Assert.Contains("NUGET_PACKAGES=/host/packages", seen, StringComparer.Ordinal);
        Assert.Contains("HTTPS_PROXY=http://proxy.invalid:3128", seen, StringComparer.Ordinal);
    }

    // ---- a runtime-only install

    [Fact]
    public void An_empty_SDK_listing_with_exit_0_is_a_runtime_only_install_and_the_runtimes_still_parse()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Good(r), _ => "true");

        PlatformListing listing = DotnetListing.Read(root, _generous);

        Assert.Equal(2, listing.Frameworks.Count);
        Assert.Empty(listing.Sdks);
    }

    [Fact]
    public void An_SDK_listing_of_empty_lines_only_is_a_runtime_only_install_too()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Good(r), _ => "printf '\\n\\n'");

        PlatformListing listing = DotnetListing.Read(root, _generous);

        Assert.Empty(listing.Sdks);
    }

    [Fact]
    public void An_SDK_listing_with_a_whitespace_only_line_is_a_line_that_does_not_parse()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out _, r => Good(r), _ => "printf '  \\n'");

        Assert.StartsWith("answered a line that does not parse from ", exception.Message, StringComparison.Ordinal);
    }

    // ---- every way it is unreadable

    [Fact]
    public void An_empty_runtime_listing_is_unreadable_and_names_the_command()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out string root, _ => "true", r => GoodSdks(r));

        Assert.Contains(Path.Combine(root, "dotnet") + " --list-runtimes", exception.Message, StringComparison.Ordinal);
        Assert.StartsWith("answered nothing: '", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(" --list-runtimes'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_non_zero_exit_is_unreadable_with_the_code_and_the_first_line_of_stderr()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out _, _ => "echo 'boom first' >&2; echo 'second' >&2; exit 3", r => GoodSdks(r));

        Assert.Contains("--list-runtimes", exception.Message, StringComparison.Ordinal);
        Assert.StartsWith("exited with code 3: boom first ('", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(" --list-runtimes')", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("second", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_non_zero_exit_of_the_SDK_listing_is_unreadable_even_with_an_empty_answer()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out _, r => Good(r), _ => "exit 4");

        Assert.Contains("--list-sdks", exception.Message, StringComparison.Ordinal);
        Assert.StartsWith("exited with code 4: '", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(" --list-sdks'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_of_the_wrong_shape_is_unreadable_and_quotes_the_line()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out _, _ => Prints("this is not a runtime line"), r => GoodSdks(r));

        Assert.Contains("--list-runtimes", exception.Message, StringComparison.Ordinal);
        Assert.StartsWith("answered a line that does not parse from ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("this is not a runtime line", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("10.0.106")]
    [InlineData("10.0.106 sdk")]
    [InlineData("10.0.106 []")]
    [InlineData("10.0.106 [/x")]
    public void An_SDK_line_of_the_wrong_shape_is_unreadable(string line)
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out _, r => Good(r), _ => Prints(line));

        Assert.Contains("--list-sdks", exception.Message, StringComparison.Ordinal);
        Assert.Contains("does not parse", exception.Message, StringComparison.Ordinal);
    }

    // The part-count and emptiness rules of one line, with the message byte for byte: the command, then the trimmed line.
    [Theory]
    [InlineData("Microsoft.NETCore.App")]
    [InlineData("Microsoft.NETCore.App 10.0.6")]
    [InlineData("10.0.6 [/x]")]
    [InlineData("Microsoft.NETCore.App  [/x]")]
    [InlineData("Microsoft.NETCore.App 10.0.6 []")]
    [InlineData("Microsoft.NETCore.App 10.0.6 [/x")]
    [InlineData("Microsoft.NETCore.App 10.0.6 /x]")]
    [InlineData("Microsoft.NETCore.App 10.0.6  [/x]")]
    public void A_runtime_line_with_the_wrong_parts_keeps_its_exact_message(string line)
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out string root, _ => Prints(line), r => GoodSdks(r));

        Assert.Equal($"answered a line that does not parse from '{Path.Combine(root, "dotnet")} --list-runtimes': {line}", exception.Message);
    }

    [Theory]
    [InlineData("[/x]")]
    [InlineData("10.0.106 ")]
    [InlineData("10.0.106  [/x]")]
    [InlineData("10.0.106 []")]
    [InlineData("10.0.106 /x]")]
    public void An_SDK_line_with_the_wrong_parts_keeps_its_exact_message(string line)
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out string root, r => Good(r), _ => Prints(line));

        Assert.Equal($"answered a line that does not parse from '{Path.Combine(root, "dotnet")} --list-sdks': {line.Trim()}", exception.Message);
    }

    [Fact]
    public void A_runtime_directory_with_spaces_inside_the_brackets_is_the_third_part_whole()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, r => Prints($"Microsoft.NETCore.App 10.0.6 [{r}/sh ared/App]"), r => GoodSdks(r));

        PlatformListing listing = DotnetListing.Read(root, _generous);

        Assert.Equal(new InstalledFramework("Microsoft.NETCore.App", "10.0.6", Path.Combine(root, "sh ared", "App", "10.0.6")), Assert.Single(listing.Frameworks));
    }

    [Fact]
    public void A_directory_outside_the_root_keeps_its_exact_message()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out string root, r => Good(r), _ => Prints("10.0.106 [/elsewhere/sdk]"));

        Assert.Equal(
            $"named the directory '{Path.Combine("/elsewhere/sdk", "10.0.106")}', which is not under the root '{root}': '{Path.Combine(root, "dotnet")} --list-sdks'",
            exception.Message);
    }

    [Fact]
    public void A_directory_outside_the_root_is_unreadable()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out _, _ => Prints("Microsoft.NETCore.App 10.0.6 [/usr/share/dotnet/shared/Microsoft.NETCore.App]"), r => GoodSdks(r));

        Assert.StartsWith("named the directory '", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not under the root", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(" --list-runtimes'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sibling_directory_that_shares_the_roots_prefix_is_outside_the_root()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out _, r => Good(r), r => Prints($"10.0.106 [{r}-evil/sdk]"));

        Assert.Contains("not under the root", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_relative_directory_is_unreadable()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out _, _ => Prints("Microsoft.NETCore.App 10.0.6 [shared/Microsoft.NETCore.App]"), r => GoodSdks(r));

        Assert.Contains("not under the root", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_version_that_climbs_out_of_its_directory_is_unreadable()
    {
        RequirePosixShell();
        PlatformUnreadableException exception = UnreadableWith(out _, r => Prints($"Microsoft.NETCore.App ../../.. [{r}/shared/Microsoft.NETCore.App]"), r => GoodSdks(r));

        Assert.Contains("not under the root", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_root_without_a_dotnet_executable_is_unreadable_not_a_crash()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = Path.Combine(directory.SideDirectory, "empty-root");
        _ = Directory.CreateDirectory(root);

        PlatformUnreadableException exception = Unreadable(root);

        Assert.StartsWith("could not be started: ", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(" --list-runtimes')", exception.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(root, "dotnet") + " --list-runtimes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dotnet_that_outlives_the_deadline_is_killed_and_unreadable()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = FakeRootAt(directory, _ => "sleep 30", r => GoodSdks(r));
        Stopwatch watch = Stopwatch.StartNew();

        PlatformUnreadableException exception = Assert.Throws<PlatformUnreadableException>(
            () => DotnetListing.Read(root, TimeSpan.FromSeconds(1)));

        watch.Stop();
        Assert.Contains("--list-runtimes", exception.Message, StringComparison.Ordinal);
        Assert.StartsWith("timed out after 1 seconds: '", exception.Message, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "the read returned after " + watch.Elapsed.ToString("c", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void A_child_that_keeps_its_output_open_past_the_deadline_is_unreadable_not_a_hang()
    {
        RequirePosixShell();
        using TempRepository directory = TempRepository.CreateNonRepository();
        // The script exits at once, but a background sleep inherits its stdout and holds the pipe open.
        string root = FakeRootAt(directory, r => "sleep 8 &\n" + Good(r), r => GoodSdks(r));
        Stopwatch watch = Stopwatch.StartNew();

        PlatformUnreadableException exception = Assert.Throws<PlatformUnreadableException>(
            () => DotnetListing.Read(root, TimeSpan.FromSeconds(2)));

        watch.Stop();
        Assert.StartsWith("output did not close within 2 seconds: '", exception.Message, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(7), "the read returned after " + watch.Elapsed.ToString("c", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void A_blank_root_is_refused_before_anything_starts()
        => _ = Assert.Throws<ArgumentException>(() => DotnetListing.Read(" ", _generous));
}
