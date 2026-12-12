using System.Runtime.InteropServices;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The owner read of the mirror fails closed (#1042, after #995 item 4): whatever way either read of the judgement fails,
/// the answer is null - which the store turns into the refusal "could not be judged" - and never a crash and never a
/// trusting answer. The failures are handed in through the read seam of <c>MirrorOwner.TryOwner</c>; the host's own reads
/// are pinned beside them (Linux goes through the gate's one stat read, which carries the glibc-older-than-2.33 fallback).
/// </summary>
public sealed class MirrorOwnerFailureTests
{
    private static Exception Failure(string kind)
    {
        return kind switch
        {
            "entry-point" => new EntryPointNotFoundException(),
            "dll" => new DllNotFoundException(),
            "invalid-operation" => new InvalidOperationException(),
            "marshal" => new MarshalDirectiveException(),
            _ => new FormatException(),
        };
    }

    [Theory]
    [InlineData("entry-point")]
    [InlineData("dll")]
    [InlineData("invalid-operation")]
    [InlineData("marshal")]
    [InlineData("any-other")]
    public void A_failing_owner_read_of_any_type_cannot_answer(string kind)
        => Assert.Null(MirrorOwner.TryOwner("/any", _ => throw Failure(kind), () => 1000));

    [Theory]
    [InlineData("entry-point")]
    [InlineData("dll")]
    [InlineData("invalid-operation")]
    [InlineData("marshal")]
    [InlineData("any-other")]
    public void A_failing_process_read_of_any_type_cannot_answer(string kind)
        => Assert.Null(MirrorOwner.TryOwner("/any", _ => 1000u, () => throw Failure(kind)));

    [Fact]
    public void An_owner_read_with_no_answer_cannot_answer_and_never_reads_the_process()
    {
        bool processRead = false;

        Assert.Null(MirrorOwner.TryOwner("/any", _ => null, () =>
        {
            processRead = true;
            return 1000;
        }));
        Assert.False(processRead);
    }

    [Fact]
    public void A_fatal_failure_of_the_read_keeps_propagating()
        => _ = Assert.Throws<FatalStubException>(() => MirrorOwner.TryOwner("/any", _ => throw new FatalStubException(), () => 1000));

    [Fact]
    public void Two_answering_reads_give_the_owner_and_the_process()
    {
        (uint owner, uint process) = Assert.NotNull(MirrorOwner.TryOwner("/any", _ => 7u, () => 9));

        Assert.Equal(7u, owner);
        Assert.Equal(9u, process);
    }

    [Fact]
    public void A_directory_the_test_creates_is_owned_by_the_process_in_the_public_read()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the owner read is the Unix half of the judgement");
        using TempRepository directory = TempRepository.CreateNonRepository();

        // The test process created the directory, so the owner read and the process read both name its effective uid:
        // equal only when both reads are wired to the right syscalls and the right struct fields.
        (uint owner, uint process) = Assert.NotNull(MirrorOwner.TryOwner(directory.SideDirectory));

        Assert.Equal(process, owner);
    }

    [Theory]
    [InlineData(Architecture.X64, "lstat$INODE64")]
    [InlineData(Architecture.Arm64, "lstat")]
    public void The_macOS_owner_read_names_the_entry_point_of_the_64_bit_inode_layout_per_architecture(Architecture architecture, string entryPoint)
        => Assert.Equal(entryPoint, MirrorOwner.MacEntryPointFor(architecture));

    [Theory]
    [InlineData(Architecture.X86)]
    [InlineData(Architecture.Arm)]
    [InlineData(Architecture.Wasm)]
    public void The_macOS_owner_read_names_no_entry_point_for_an_architecture_with_no_declared_layout(Architecture architecture)
        => Assert.Null(MirrorOwner.MacEntryPointFor(architecture));

    // A fatal failure of the runtime's own kind (a corrupted state), as a subtype: the type itself is reserved to the runtime.
    private sealed class FatalStubException : SEHException;
}
