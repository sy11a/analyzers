namespace Sy11a.Lint.Cli.Profile;

// Every profile refusal - guard, manifest, policy version, a missing file -
// is this id at exit 2. The name "SY-PROFILE" was approved by the operator
// on 2026-10-19 and is final, so it lives in this one constant.
internal static class ProfileProblemIds
{
    internal const string Profile = "SY-PROFILE";
}