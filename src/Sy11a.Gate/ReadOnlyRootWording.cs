namespace Sy11a.Gate;

// How ReadOnlyRootChecks names one read-only root in its refusals: `What`
// the root ("the profile workspace"), `Tag` what follows its path (" (NUGET_PACKAGES)",
// or empty), `Kept` what the sandbox could not keep read-only ("it", "the
// lint's verified packages") and `Reference` the decision and issue the
// refusal cites.
internal sealed record ReadOnlyRootWording(string What, string Tag, string Kept, string Reference);
