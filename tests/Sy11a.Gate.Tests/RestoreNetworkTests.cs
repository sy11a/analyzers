namespace Sy11a.Gate.Tests;

// #1438 part b: RestoreNetwork.Prepare writes the restore's resolv.conf into a directory the gate owns - pasta's DNS
// forwarder and nothing else - and answers the network that binds it, with the decision's program paths. The run
// directory was writable to the previous sandbox of the run, so an entry planted there (a link to a file of the user's) is
// replaced, never followed by the gate's write; a directory that cannot hold the file is the plan's SY-SANDBOX.
public sealed class RestoreNetworkTests
{
    private const string VictimContent = "the user's file";

    private static readonly RestoreNetworkPrograms _programs = new("/usr/bin/setpriv", "/usr/bin/unshare", "/usr/bin/pasta");

    // A file of the user's, and a link to it at `link` - what the previous sandbox of the run could plant there.
    private static string PlantLinkToAVictim(TempDirectory temp, string link)
    {
        string victim = temp.WriteFile("victim.txt", VictimContent);
        _ = File.CreateSymbolicLink(link, victim);
        return victim;
    }

    // The resolv.conf is the gate's own regular file with exactly the forwarder line, and the linked file is unchanged.
    private static void AssertWrittenFreshAndTheVictimUntouched(RestoreNetwork network, string victim)
    {
        Assert.Equal(VictimContent, File.ReadAllText(victim));
        Assert.Null(new FileInfo(network.ResolvConfPath).LinkTarget);
        Assert.Equal(RestoreNetwork.ResolvConfContent, File.ReadAllText(network.ResolvConfPath));
    }

    [Fact]
    public void ResolvConfContent_NamesPastasForwarderAndNothingElse()
        => Assert.Equal("nameserver 169.254.1.1\n", RestoreNetwork.ResolvConfContent);

    [Fact]
    public void Prepare_WritesTheResolvConfAndCarriesTheProgramPaths()
    {
        using TempDirectory temp = new();

        RestoreNetwork network = RestoreNetwork.Prepare(_programs, temp.Path);

        Assert.Equal(Path.Combine(temp.Path, "resolv.conf"), network.ResolvConfPath);
        Assert.Equal(RestoreNetwork.ResolvConfContent, File.ReadAllText(network.ResolvConfPath));
        Assert.Equal(_programs.SetprivPath, network.SetprivPath);
        Assert.Equal(_programs.UnsharePath, network.UnsharePath);
        Assert.Equal(_programs.PastaPath, network.PastaPath);
    }

    [Fact]
    public void Prepare_ALinkPlantedAtTheResolvConf_IsReplacedNotFollowed()
    {
        using TempDirectory temp = new();
        string victim = PlantLinkToAVictim(temp, temp.Combine("resolv.conf"));

        RestoreNetwork network = RestoreNetwork.Prepare(_programs, temp.Path);

        AssertWrittenFreshAndTheVictimUntouched(network, victim);
    }

    [Fact]
    public void RewriteResolvConf_AfterTheFileWasReplaced_WritesItFreshAgain()
    {
        using TempDirectory temp = new();
        RestoreNetwork network = RestoreNetwork.Prepare(_programs, temp.Path);
        File.Delete(network.ResolvConfPath);
        string victim = PlantLinkToAVictim(temp, network.ResolvConfPath);

        network.RewriteResolvConf();

        AssertWrittenFreshAndTheVictimUntouched(network, victim);
    }

    [Fact]
    public void Prepare_ADirectoryThatDoesNotExist_IsASandboxRefusalNamingTheFile()
    {
        using TempDirectory temp = new();
        string missing = temp.Combine("absent");

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => RestoreNetwork.Prepare(_programs, missing));

        Assert.Contains(Path.Combine(missing, "resolv.conf"), ex.Message, StringComparison.Ordinal);
    }
}
