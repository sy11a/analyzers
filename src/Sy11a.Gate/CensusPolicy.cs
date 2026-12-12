namespace Sy11a.Gate;

// Package policy numbers the census uses to draw its draft profile
// (0006 R-033). The maintainer set these on 2026-10-19 as defaults to
// check against the first census run; tune them after the data
// arrives, not before.
public static class CensusPolicy
{
    // A variant is the census's pick when it holds at least this share
    // of the family's sites (the "80% line"). A family below the line
    // becomes `none` with the per-variant shares in the reason.
    public const double VariantShare = 0.80;

    // A consistency rule is kept at the policy's severity when its
    // findings touch at most this share of the repository's C# files.
    public const double AlmostNoFindingsFileShare = 0.01;

    // ... and number at most this many findings. Both conditions must
    // hold: a kept rule may have up to 5 findings in at most 1% of
    // the C# files - up to 5 files in a 500-file repository, and the
    // findings cap prevents a 1% file share from being satisfied by
    // 100 findings in a single file.
    public const int AlmostNoFindingsCount = 5;

    // The reason written for a variant rule whose family has no counter
    // yet (0006 R-031, ruling 2). Stable text, so the S3 overlay guard
    // can treat it as a known string without surprise.
    public const string NoCounterReason = "no variant counter yet";
}