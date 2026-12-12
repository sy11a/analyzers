namespace Sy11a.Gate.Tests;

// #1465: once the sandbox closes all of /run with its own tmpfs, a host /etc/resolv.conf that is a link into /run (Fedora's
// systemd-resolved stub) dangles inside, and bwrap cannot bind the restore's resolv.conf onto it. ResolvConfDestination
// follows the chain link by link and answers its first hop under /run (a /var/run hop counts as /run), else /etc/resolv.conf
// itself; a loop or more links than the kernel follows (40) fails closed. The pure overload takes the one-hop readlink, so
// the rows drive any chain without the host's /etc. ClosesRun: the sandbox closes /run when it exists, and refuses a /var/run
// that is not a link to it (a second, open /run beside the closed one). Temp directories stand in for both.
public sealed class ResolvConfDestinationTests
{
    private const string Etc = "/etc/resolv.conf";

    private const string Stub = "/run/systemd/resolve/stub-resolv.conf";

    private const string TooManyLinks =
        "/etc/resolv.conf passes through more than 40 links; the restore sandbox cannot place its resolv.conf (decision 0009, #1465)";

    // A readlink over `chain`, written "link>target|link>target": a path not on the list is no link.
    private static Func<string, string?> ReadLinkOf(string chain)
    {
        Dictionary<string, string> links = [with(StringComparer.Ordinal)];
        foreach (string hop in chain.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = hop.Split('>');
            links.Add(parts[0], parts[1]);
        }

        return path => links.TryGetValue(path, out string? target) ? target : null;
    }

    // `count` links: /etc/resolv.conf -> /etc/l1 -> ... -> /etc/l<count-1> -> /run/stub.conf.
    private static Func<string, string?> ChainOfLinks(int count)
    {
        static string Name(int index) => index is 0 ? Etc : "/etc/l" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ReadLinkOf(string.Join('|', Enumerable.Range(0, count).Select(index => Name(index) + ">" + (index == count - 1 ? "/run/stub.conf" : Name(index + 1)))));
    }

    [Theory]
    [InlineData("", Etc)]
    [InlineData("/etc/resolv.conf>/run/systemd/resolve/stub-resolv.conf", Stub)]
    [InlineData("/etc/resolv.conf>../run/systemd/resolve/stub-resolv.conf", Stub)]
    [InlineData("/etc/resolv.conf>/var/run/NetworkManager/resolv.conf", "/run/NetworkManager/resolv.conf")]
    [InlineData("/etc/resolv.conf>/etc/alt/resolv.conf|/etc/alt/resolv.conf>../../var/run/x/resolv.conf", "/run/x/resolv.conf")]
    [InlineData("/etc/resolv.conf>alt/resolv.conf|/etc/alt/resolv.conf>/run/systemd/resolve/stub-resolv.conf", Stub)]
    [InlineData("/etc/resolv.conf>/etc/resolvconf/resolv.conf|/etc/resolvconf/resolv.conf>/usr/lib/resolv.conf", Etc)]
    [InlineData("/etc/resolv.conf>/runx/resolv.conf", Etc)]
    [InlineData("/etc/resolv.conf>/run", Etc)]
    [InlineData("/etc/resolv.conf>/srv/dns/stub.conf|/srv/dns>/run/systemd/resolve", "/run/systemd/resolve/stub.conf")]
    [InlineData("/etc>/private/etc|/private/etc/resolv.conf>/run/x.conf", "/run/x.conf")]
    [InlineData("/etc>private/etc|/private/etc/resolv.conf>../../run/x.conf", "/run/x.conf")]
    [InlineData("/etc>/private/etc", Etc)]
    [InlineData("/etc/resolv.conf>/srv/a/x|/srv>/data/srv|/data/srv/a/x>/srv/a/y|/data/srv/a/y>/run/y.conf", "/run/y.conf")]
    public void ResolvConfDestination_FollowsTheChainToItsFirstHopUnderRun(string chain, string expected)
        => Assert.Equal(expected, BuildSandboxArguments.ResolvConfDestination(ReadLinkOf(chain)));

    [Theory]
    [InlineData("/etc/resolv.conf>/etc/a|/etc/a>/etc/resolv.conf", "/etc/resolv.conf")]
    [InlineData("/etc/resolv.conf>/etc/a|/etc/a>b|/etc/b>/etc/a", "/etc/a")]
    [InlineData("/etc/resolv.conf>/etc/resolv.conf", "/etc/resolv.conf")]
    public void ResolvConfDestination_ALinkLoop_IsRefusedNamingWhereItCloses(string chain, string at)
    {
        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.ResolvConfDestination(ReadLinkOf(chain)));

        Assert.Equal(
            $"/etc/resolv.conf is a link loop (at {at}); the restore sandbox cannot place its resolv.conf (decision 0009, #1465)",
            refused.Message);
    }

    // The kernel's MAXSYMLINKS: the 40th link is followed (its target under /run is the answer), a 41st is refused.
    [Fact]
    public void ResolvConfDestination_FortyLinks_AreFollowed()
        => Assert.Equal("/run/stub.conf", BuildSandboxArguments.ResolvConfDestination(ChainOfLinks(40)));

    // #1465 review: folder links count toward the cap as file links do - /etc -> /d1 -> ... -> /d<count-1>, then
    // /d<count-1>/resolv.conf -> /run/stub.conf, `count` links in all.
    // The answer is the destination, or the refusal's message.
    [Theory]
    [InlineData(40, "/run/stub.conf")]
    [InlineData(41, TooManyLinks)]
    public void ResolvConfDestination_TheLinkCap_CountsFolderLinks(int count, string expected)
    {
        static string Folder(int index) => index is 0 ? "/etc" : "/d" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        List<string> links = [.. Enumerable.Range(0, count - 1).Select(index => Folder(index) + ">" + Folder(index + 1)), Folder(count - 1) + "/resolv.conf>/run/stub.conf"];
        Func<string, string?> readLink = ReadLinkOf(string.Join('|', links));

        Assert.Equal(expected, DestinationOrRefusal(readLink));
    }

    private static string DestinationOrRefusal(Func<string, string?> readLink)
    {
        try
        {
            return BuildSandboxArguments.ResolvConfDestination(readLink);
        }
        catch (BuildSandboxException refusal)
        {
            return refusal.Message;
        }
    }

    [Fact]
    public void ResolvConfDestination_FortyOneLinks_AreRefused()
    {
        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.ResolvConfDestination(ChainOfLinks(41)));

        Assert.Equal(
            "/etc/resolv.conf passes through more than 40 links; the restore sandbox cannot place its resolv.conf (decision 0009, #1465)",
            refused.Message);
    }

    // The host overload answers one of the two shapes: /etc/resolv.conf itself, or a path under /run.
    [Fact]
    public void ResolvConfDestination_OnThisHost_IsTheFileItselfOrAHopUnderRun()
    {
        string destination = BuildSandboxArguments.ResolvConfDestination();

        Assert.True(
            destination is Etc || destination.StartsWith("/run/", StringComparison.Ordinal),
            "the destination is neither /etc/resolv.conf nor under /run: " + destination);
    }

    [Theory]
    [InlineData("absent", true)]
    [InlineData("link", true)]
    [InlineData("relative link", true)]
    [InlineData("no run", false)]
    public void ClosesRun_AnAbsentVarRunOrALinkToRun_ClosesRunWhenItExists(string shape, bool closes)
    {
        using TempDirectory temp = new();
        string run = temp.Combine("run");
        string varRun = temp.Combine("var-run");
        if (shape is not "no run")
        {
            _ = Directory.CreateDirectory(run);
        }

        PlantVarRun(shape, varRun, run);

        Assert.Equal(closes, BuildSandboxArguments.ClosesRun(run, varRun));
    }

    [Theory]
    [InlineData("directory")]
    [InlineData("file")]
    [InlineData("link elsewhere")]
    [InlineData("dangling link")]
    public void ClosesRun_AVarRunThatIsNoLinkToRun_IsRefused(string shape)
    {
        using TempDirectory temp = new();
        string run = Directory.CreateDirectory(temp.Combine("run")).FullName;
        string varRun = temp.Combine("var-run");
        _ = Directory.CreateDirectory(temp.Combine("elsewhere"));
        PlantVarRun(shape, varRun, run);

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.ClosesRun(run, varRun));

        Assert.Equal($"{varRun} is not a link to {run} (decision 0009, #1465)", refused.Message);
    }

    // #1465 review: a /var/run or a /run whose links loop cannot be resolved, so the gate cannot tell whether the sandbox closes
    // /run: refused, naming the path. For the looping /run, /var/run is a link to a real folder, so the walk reaches /run.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClosesRun_ALoopingVarRunOrRun_IsRefusedNamingIt(bool loopingVarRun)
    {
        using TempDirectory temp = new();
        string run = temp.Combine("run");
        string varRun = temp.Combine("var-run");
        string looping = loopingVarRun ? varRun : run;
        _ = Directory.CreateSymbolicLink(looping, temp.Combine("loop-back"));
        _ = Directory.CreateSymbolicLink(temp.Combine("loop-back"), looping);
        if (!loopingVarRun)
        {
            _ = Directory.CreateSymbolicLink(varRun, Directory.CreateDirectory(temp.Combine("elsewhere")).FullName);
        }

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.ClosesRun(run, varRun));

        Assert.Equal(
            $"{looping} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the gate cannot tell whether the sandbox closes /run (decision 0009, #1465)",
            refused.Message);
    }

    private static void PlantVarRun(string shape, string varRun, string run)
    {
        string elsewhere = Path.Combine(Path.GetDirectoryName(run)!, "elsewhere");
        switch (shape)
        {
            case "link":
                {
                    _ = Directory.CreateSymbolicLink(varRun, run);
                    break;
                }

            case "relative link":
                {
                    _ = Directory.CreateSymbolicLink(varRun, Path.GetFileName(run));
                    break;
                }

            case "directory":
                {
                    _ = Directory.CreateDirectory(varRun);
                    break;
                }

            case "file":
                {
                    File.WriteAllText(varRun, "not a link");
                    break;
                }

            case "link elsewhere":
                {
                    _ = Directory.CreateSymbolicLink(varRun, elsewhere);
                    break;
                }

            case "dangling link":
                {
                    _ = Directory.CreateSymbolicLink(varRun, Path.Combine(elsewhere, "gone"));
                    break;
                }
        }
    }
}
