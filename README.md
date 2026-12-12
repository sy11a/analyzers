# sy11a_analyzers

An agent-first code-quality gate for .NET. Its first users are coding agents and the reviews of their pull requests,
not the IDE. Every finding comes with what to do about it, and the gate fails closed: what it cannot check is never
reported as clean.

The gate is released as five packages with one version, published to the `sy11a` GitHub Packages feed. A consumer pins
all of them to the same version: the policy package in `Directory.Packages.props`, the three tools in
`.config/dotnet-tools.json`.

The `--affected` mode of the gates (`sy11a-lint`, `sy11a-arch`, `sy11a-test`) works in a sparse checkout too; there it
needs git 2.35 or newer (`git add --sparse`).

On Linux the gates run repository code in a bubblewrap sandbox and fail closed without it (`SY-SANDBOX`, exit `2`).
The machine needs:
- `bwrap` (bubblewrap) and unprivileged user namespaces;
- `pasta` (the `passt` package), which gives the restores a network namespace of their own;
- `setpriv` and `unshare` from util-linux.

A TMPDIR outside `/tmp` and `$HOME`, or equal to `$HOME`, is refused.

| Package | What it is |
|---|---|
| `Sy11a.Analyzers` | The policy: a curated set of Roslyn analyzers (Microsoft CA/IDE, Meziantou, Roslynator, VS Threading, BannedApi), pinned exactly, with a reasoned severity for every rule, plus the own `SY` rules |
| `sy11a-lint` | The code gate: build, findings, bypass detection, the trust chain, profile mode |
| `sy11a-arch` | The architecture gate: the manifest, references, cycles, metrics, shapes, duplicates, the review pack |
| `sy11a-test` | The test gate: test tiers, changed-line coverage, flaky and deleted tests, mutation testing |
| `Sy11a.Templates` | `dotnet new` templates for the approved code shapes |

## sy11a-lint

- `check --full`, `--affected` and `--changed` build the code and print compact findings grouped by rule. Each rule
  carries why/do/not text from the rule catalog.
- Every suppression of a gated rule is a finding, and one on a changed line fails at its own line. Changed build
  properties, package sources and `nuget.config` tricks, and failed source generators count as gate bypasses.
- The trust chain: the analyzer packages, the policy files and the MSBuild files are verified against their hashes
  before the build. The restore and the build run in a bubblewrap sandbox on Linux, and every policy package is
  checked again after the restore. The scan reads the same bytes the trust check hashed.
- Repository checks (`SYR`), the policy version lockstep (`SY-POLICYVERSION`), the SDK pin, and code that builds
  without the policy (`SY-NOPOLICY`).
- `bump <version>` moves a repository to another gate version.

## Profile mode: repositories we do not own

Profile mode gates our changes in a repository whose code does not follow the house policy (case 0006).

- `check --census --workspace` measures the codebase (findings per rule, files, language versions, the code-style
  variants it uses) and writes a draft profile that matches its habits.
- The profile overlays the policy: the codebase's habits warn, while new problems on changed lines, the Security core,
  the approved architecture rules and the house bans block. A file that follows a habit keeps it.
- House rules come from the workspace's own `BannedSymbols.txt`; `verdicts.yaml` records decisions on single findings.
- Builds run with `dotnet`, or with msbuild for non-SDK projects through a replay of the build log.

## sy11a-arch

- `init` writes `architecture.yaml` (layers, allowed references, debt) from the current code; `check` finds forbidden
  and unused project references, namespace cycles, dead manifest names, and new references on changed lines.
- Metric thresholds (complexity, maintainability, class coupling, inheritance depth) with debt for existing code; a
  touched symbol may not get worse.
- Shape rules `SYA0201`–`SYA0205` and a catalog of patterns; `SYA1201` duplicate detection with a pinned jscpd, as
  review evidence.
- `pack --diff`, the review pack for a pull request: metrics, change coupling, structure, reuse candidates, similar
  code. `similar`, `refs` and the module diagram answer single questions.

## sy11a-test

- Test tiers (small, medium, large) with time limits; small tests run sandboxed. Mock, assertion, snapshot and retry
  libraries are banned in test projects.
- `check` reports changed-line coverage, flaky tests (`SYT-FLAKY`), deleted tests (`SYT-DELETED`), complex methods with
  little coverage, production projects no test project references (`SYT-UNTESTED`), the test pyramid and the slowest
  tests.
- `mutate --affected` and `--full` run a pinned Stryker in a sandbox and rank the survivors by method complexity.

## Status

Every MVP feature is on `master` and released. The last MVP step is the Windows acceptance run (#300). Versions and
user-visible changes are in [CHANGELOG.md](CHANGELOG.md).

## Read more

| Where | What |
|---|---|
| [docs/cases/](docs/cases/) | One spec per unit of work: [0001](docs/cases/0001-sy11a-analyzers/spec.md) the gate, [0002](docs/cases/0002-test-gate/spec.md) tests, [0003](docs/cases/0003-architecture-gate/spec.md) to [0005](docs/cases/0005-pack-plan-catalog/spec.md) architecture, [0006](docs/cases/0006-legacy-profile/spec.md) profile mode, [0007](docs/cases/0007-dogfood/findings.md) the dogfood findings, [0009](docs/cases/0009-docs-gate/spec.md) the docs gate `sy11a-docs`, [0010](docs/cases/0010-git-gate/spec.md) the git gate `sy11a-git`, [0011](docs/cases/0011-vulnerability-gate/spec.md) the vulnerability gate `sy11a-deps`, [0013](docs/cases/0013-opsec-gate/spec.md) the opsec gate `sy11a-opsec` |
| [docs/decisions/](docs/decisions/) | Decisions that outlive a case, for example [0009](docs/decisions/0009-sandboxed-build-for-analyzer-trust.md), the sandboxed build |
| [docs/reference/check-report.md](docs/reference/check-report.md) | The `check` report format |
| [CLAUDE.md](CLAUDE.md) | How work on this repository is done and verified |
