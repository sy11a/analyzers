### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SYT0001 | Sy11a.Tests | Error | Test project declares no valid test tier
SYT0002 | Sy11a.Tests | Error | Test project references test support of a higher or invalid tier
SYT0003 | Sy11a.Tests | Error | Test project is not xUnit v3 on Microsoft.Testing.Platform
SYT0004 | Sy11a.Tests | Error | xunit.v3 version is below the policy floor or set inline
SYT0005 | Sy11a.Tests | Error | Test project target framework differs from a referenced project
SYT0006 | Sy11a.Tests | Error | Test project sets an MTP property that xUnit v3 already provides
SYT0007 | Sy11a.Tests | Error | Test overwrites a stored file behind a configuration switch
SYT0008 | Sy11a.Tests | Error | Test loop retries a failing action by hand
SYT0009 | Sy11a.Tests | Error | Test project does not reference coverlet.MTP at the pinned version
SYT0010 | Sy11a.Tests | Error | Test spells the version of a pinned package as a literal
