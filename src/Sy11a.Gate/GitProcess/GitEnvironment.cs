using System.Diagnostics;

namespace Sy11a.Gate.GitProcess;

// The one environment every git a gate starts runs with (#893): whatever
// checkout git is pointed at, its .git directory and config are words of
// the code under review, not of the operator. What the layers below
// guarantee: no transport (https alone where a fetch happens on purpose,
// ApplyAllowingFetch), no fsmonitor command, no hook, no signature
// verification program, no submodule diff command, no credential helper
// and no askpass program, no alternate-refs command of the config, no
// automatic gc or maintenance, no replace refs, no prompt, no inherited
// GIT_* variable, no inherited loader, shell or editor variable, and no
// PATH entry at or below the current directory or the repository (#921:
// GitExecutable.SafePath drops them, so no program git resolves by name
// — a credential helper, a pager — is one committed in the checkout).
//
// The model behind the strip of the inherited variables (#893, #921,
// #952): the environment is harmless, the repository content is hostile.
// A variable that points into the checkout is a hostile word, whichever
// program reads it, so the strip takes these families of them. The sweep
// takes four prefixes — GIT_, DYLD_, LD_ and BASH_FUNC_ — because the
// names in those families are the caller's own or the reader's own, so
// no fixed list of them keeps up; every other name goes one by one.
// - the git family: GIT_DIR, GIT_INDEX_FILE or GIT_OBJECT_DIRECTORY
//   point a read at a foreign repository, index or object store;
//   GIT_CONFIG_GLOBAL and GIT_CONFIG_SYSTEM inject or replace a config;
//   GIT_EXTERNAL_DIFF, GIT_SSH_COMMAND or GIT_EXEC_PATH name a command
//   or a git to run. The family goes by prefix: git's words are more
//   than any fixed list keeps up with — a GIT_ word of a newer git is
//   one this gate never heard of.
// - the config-injection family of git (#822): GIT_CONFIG_PARAMETERS,
//   GIT_CONFIG_COUNT and every GIT_CONFIG_KEY_<n> / GIT_CONFIG_VALUE_<n>
//   pair inject a config into the git of the child, and a config of the
//   checkout is hostile — a core.fsmonitor of it would run its command.
//   They go with the other GIT_ words, and by prefix: the n of a pair is
//   the caller's own count, never a fixed number of names here.
// - the loader family: LD_PRELOAD, LD_LIBRARY_PATH, LD_AUDIT and every
//   other LD_* name (the DYLD_* family is macOS's spelling of the same
//   two) name a library the loader loads into the child before the
//   child's own code runs, so a library of the checkout is a program of
//   the code under review. The loader reads the name before that code
//   runs at all, so the family goes by prefix: no fixed list of names
//   keeps up with what the loader reads. glibc's one non-LD_ loader
//   word, GCONV_PATH, names the iconv module path a commit's encoding
//   header chooses to load — no prefix to sweep, so it goes by name,
//   and with it LOCPATH, the locale data glibc loads (#1219).
// - the exported-functions family: a BASH_FUNC_<name>%% word carries a
//   bash function exported into the environment, and an `sh -c` child
//   imports it by that name and runs it. The family goes by prefix too:
//   the name of the function is the caller's own, so no fixed list of
//   names keeps up with it.
// - the askpass family: SSH_ASKPASS names the program an askpass runs
//   where a prompt would be, and SSH_ASKPASS_REQUIRE makes that askpass
//   run where a terminal is there. Neither carries a prefix to sweep,
//   so the two go by exact name: no other name answers to either.
// - the shell and editor family: BASH_ENV and ENV name a file a shell
//   sources before it runs anything, SHELLOPTS, BASHOPTS and PS4 run
//   code in an `sh -c` child (the shell's own options and the prompt
//   command it expands), and PAGER, EDITOR and VISUAL name a program
//   git or a child runs. Their names are exact: no other name answers
//   to any of them. BASH_ENV and ENV are the shell's half of the
//   interpreter class below, and their names live in that class's list,
//   so one place holds them for every path.
// - the interpreter class (#1042): the names that make an interpreter
//   load a module, a hook or an engine of the checkout before the
//   child's own code runs. The class has three halves, and the names of
//   each half live in one place (the lists below): the shell's half (the
//   file a shell sources — BASH_ENV, ENV), the loader's half (the library
//   the loader loads into the child — LD_PRELOAD, LD_LIBRARY_PATH and
//   every other LD_ name, the family the header's loader family already
//   sweeps by prefix) and the rest: node's own options — the module one
//   of them loads — and the module path node searches, the assembly the
//   .NET host loads into the runtime before the application runs, and the
//   config file and the engine directory the TLS stack of an https fetch
//   reads. The class is the same shape everywhere it goes: the child
//   must not inherit a planted value.
// The names the class was missing (#1042's follow-up) join the class's
// "rest" half — the one the children that are not git take and the git
// children do not:
// - OPENSSL_MODULES: the directory OpenSSL searches for its modules,
//   beside the config file and the engine directory OPENSSL_CONF and
//   OPENSSL_ENGINES name. A module of the checkout is a program the
//   TLS stack loads before the child's own code runs.
// - CORECLR_ENABLE_PROFILING, CORECLR_PROFILER and the CORECLR_PROFILER_PATH
//   family: the runtime's own profiler switch and the profiler's id, and the path of the profiler the
//   runtime loads into the child before the application's own code runs
//   — a planted profiler path is code the runtime runs. The switch is
//   one exact name; the path is a family and goes by prefix
//   (CORECLR_PROFILER_PATH, CORECLR_PROFILER_PATH_32,
//   CORECLR_PROFILER_PATH_64 and every other name of that prefix), the
//   way the loader's half goes by prefix: no fixed list of names keeps
//   up with what the runtime reads.
// - CORECLR_ENABLE_NOTIFICATION_PROFILERS and the
//   CORECLR_NOTIFICATION_PROFILERS family: the runtime's second
//   profiler-loading path. The switch is one exact name; the list is a
//   family and goes by prefix (CORECLR_NOTIFICATION_PROFILERS, its _32
//   and _64 forms, the runtime's _ARM32 and _ARM64 forms and every other
//   name of that prefix).
// - DOTNET_SHARED_STORE: an extra store the .NET host probes for
//   assemblies, one exact name.
// - DOTNET_ADDITIONAL_DEPS: extra .deps.json files whose managed and
//   native assets the runtime loads beside the application's own.
// - TAR_OPTIONS: the options the tar child reads — a planted one adds
//   flags to tar, and a flag of tar can be a checkpoint action that
//   runs a command of the checkout.
// A .NET name and a tar name are words no native git reads, so the git
// children keep the behaviour #952 and #1136 gave them, and the
// children that are not git take these with the rest of the class.
// Those children also get the gate's shared `-c` settings, as
// GIT_CONFIG_COUNT / GIT_CONFIG_KEY_<n> / GIT_CONFIG_VALUE_<n>
// (ApplyEnvironment): the git that gh or jscpd starts reads them.
// The children that are not git take the whole class (#1042): the arch
// gate's jscpd child (ApplyEnvironment) and the ApplyPath-only children
// (the Catalog's dotnet and tar, the test gate's docker — they get the
// filtered PATH, and from #1042 the class as well). One class, one
// place: the names live in the class's lists below, and every path takes
// the half it takes from them.
// The git children keep the behaviour #952 gave them (merged and
// reviewed): they take the shell's half and the loader's half of the
// class — the names #952 knew — and no other name of it.
// The class is taken on each child's own ProcessStartInfo.Environment and
// nowhere else: the gate never mutates its own process environment, so a
// child's own environment is the only place a planted value can be taken
// from.
// The https fetch is not a child at all: it runs in the gate's own
// process (ToolDownload.DownloadToFileAsync), so there is no
// ProcessStartInfo of a child to strip, and the gate does not mutate its
// own process environment. The fetch takes no interpreter class (#1042):
// its trust rests on the pinned URL and the SHA-256 check, and the gate's
// environment is the operator's — the fetch's own comment says why.
// The filter drivers named by .gitattributes
// are closed too (#911), but by the callers whose git hashes or converts
// the working tree, not here: a driver name is a word of the repository
// (filter.<name>.…), so no fixed `-c` list defuses it. GitFilterDrivers
// reads the names from the config and hands each caller the `-c` settings
// that empty its clean, smudge and process programs and drop its
// required flag.
//
// No user or system config file either (#1446): the gate runs git on the
// host after sandboxed code of the checkout has run, and the sandboxes
// bind / writable and only $HOME read-only, so a config directory outside
// $HOME is a word of the code under review too. git reads its global
// config, its default excludes file and its default attributes file from
// $XDG_CONFIG_HOME/git/ (config, ignore, attributes) — and from
// $HOME/.config/git/ when that is unset — so a planted ignore hides an
// untracked file from the change set (a false green), and a planted
// config runs a command on the host (diff.external, a textconv,
// core.fsmonitor, core.hooksPath). Three layers close it:
// - GIT_CONFIG_GLOBAL=/dev/null (git 2.32+): no ~/.gitconfig and no
//   $XDG_CONFIG_HOME/git/config is read; GIT_CONFIG_NOSYSTEM=1: no system
//   config (root-owned, but no word of the operator's run either). Both
//   are set after the strip (SetOwnEnvironment), so no inherited value
//   undoes them. GIT_CONFIG_GLOBAL is not on GitEnvAllowlist, so no
//   caller names it; GIT_CONFIG_NOSYSTEM is, but only with the value 1
//   (a caller's word repeats it), so no caller's word undoes either.
// - core.excludesFile and core.attributesFile set empty in the shared
//   `-c` list: their defaults are the XDG or $HOME/.config paths above,
//   and GIT_CONFIG_GLOBAL does not change the defaults, only the config
//   file. A command-line `-c` (or, under a non-git child, the
//   GIT_CONFIG_COUNT words) is the one place that names them for every
//   git, the gh reader's included; the empty value names no file.
// - XDG_CONFIG_HOME goes from the git children (Apply,
//   ApplyAllowingFetch) and from the gh reader's gh (ApplyGhEnvironment):
//   an older git that ignores GIT_CONFIG_GLOBAL (before 2.32) then falls
//   back to $HOME, read-only in the sandboxes. gh reads its own login
//   from $XDG_CONFIG_HOME/gh, so it gets that directory as GH_CONFIG_DIR
//   instead, the one gh itself would resolve; the git gh starts gets the
//   two layers above and no XDG_CONFIG_HOME. The jscpd child
//   (ApplyEnvironment) keeps XDG_CONFIG_HOME: a git it starts gets the
//   two layers above, and on a git before 2.32 the global config under
//   that directory is still read.
// The one fetch (ApplyAllowingFetch) keeps the operator's global config
// in $HOME, and only there: an https fetch needs the operator's own
// http.sslCAInfo or proxy, and ~/.gitconfig and ~/.config/git/config lie
// under the read-only $HOME. It drops GIT_CONFIG_GLOBAL again, and with
// XDG_CONFIG_HOME gone git reads its global config from $HOME alone —
// and whatever that config includes (include.path, includeIf), which
// may name a file outside $HOME.
// The cost is the operator's own settings outside the fetch: the user's
// safe.directory, identity and every other global key no longer reach a
// local git. A checkout owned by another user is refused as dubious
// ownership (fail closed); the gate does not pass `-c safe.directory`
// itself, because that would turn the ownership check off for the code
// under review. An operator whose fetch config lies under an
// XDG_CONFIG_HOME outside $HOME loses it too: the fetch then fails, it
// does not pass.
public static class GitEnvironment
{
    // The names the strip takes by exact name, not by prefix — which
    // family each serves, and why, the header's family list says (#952).
    // BASH_ENV and ENV are not here: they are the shell's half of the
    // interpreter class below, and the class's names live in one place.
    private static readonly string[] _strippedNames =
    [
        "SSH_ASKPASS",
        "SSH_ASKPASS_REQUIRE",
        "SHELLOPTS",
        "BASHOPTS",
        "PS4",
        "PAGER",
        "EDITOR",
        "VISUAL",
    ];

    // The user config directory git reads its global config, excludes
    // and attributes from (#1446); the list the git children and the gh
    // reader's gh take (RemoveConfigHome).
    private static readonly string[] _configHomeNames =
    [
        "XDG_CONFIG_HOME",
    ];

    // The interpreter class, one place and one list per name or prefix
    // family (#1042): the names that make an interpreter load a module, a
    // hook or an engine of the checkout before the child's own code runs.
    // Every path takes the half it takes from these lists, so the rule and
    // its names never drift apart.
    // - the shell's half (_shellNames): the file a shell sources before
    //   it runs anything. The git children have taken these two by exact
    //   name since #952, and their behaviour must not change (#952 is
    //   merged and reviewed), so the children that are not git take them
    //   from here.
    // - the loader's half (_loaderPrefixes below): the library the loader
    //   loads into the child before the child's own code runs. The family
    //   goes by prefix, as the header's loader family goes: no fixed
    //   list of names keeps up with what the loader reads.
    // - the rest (_interpreterNames): node's own options — the module one
    //   of them loads — and the module path node searches; the assembly
    //   the .NET host loads into the runtime before the application runs;
    //   the config file and the engine directory the TLS stack of an
    //   https fetch reads. The children that are not git take these; the
    //   git children keep the behaviour #952 gave them. The names the
    //   class was missing join them here (#1042's follow-up): the module
    //   directory OpenSSL searches (OPENSSL_MODULES), the runtime's
    //   profiler switch (CORECLR_ENABLE_PROFILING), the extra .deps.json
    //   files whose assets the runtime loads (DOTNET_ADDITIONAL_DEPS) and the
    //   options the tar child reads (TAR_OPTIONS), the runtime's switch
    //   for notification profilers (CORECLR_ENABLE_NOTIFICATION_PROFILERS)
    //   and the extra probing store of the host (DOTNET_SHARED_STORE).
    //   The .NET 11 runtime reads the DOTNET_ spellings of the profiler
    //   switches before the CORECLR_ ones (dotnet/runtime #121646), so
    //   DOTNET_ENABLE_PROFILING, DOTNET_PROFILER and
    //   DOTNET_ENABLE_NOTIFICATION_PROFILERS join them. The native code
    //   the runtime loads by a setting of its own — the garbage collector
    //   (GCPath, GCName), the JIT (JitName, AltJitName) — and the
    //   diagnostic ports that can attach a profiler at startup
    //   (DiagnosticPorts) are named in both prefixes the runtime reads,
    //   DOTNET_ and COMPlus_. The redirections of a dotnet child's restore
    //   and build go by exact name too (#1042): the credential-provider
    //   plugins NuGet runs during a restore (NUGET_PLUGIN_PATHS and its
    //   per-framework spellings NUGET_NETCORE_PLUGIN_PATHS and
    //   NUGET_NETFX_PLUGIN_PATHS, NuGet.Client
    //   NuGet.Protocol/Plugins/EnvironmentVariableConstants.cs), the SDK
    //   directories the MSBuild SDK resolver reads
    //   (DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR, DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR,
    //   DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER,
    //   dotnet/sdk MSBuildSdkResolver.cs), and the
    //   directory a single-file app extracts its native libraries to and
    //   reuses (DOTNET_BUNDLE_EXTRACT_BASE_DIR, dotnet/runtime
    //   bundle/extractor.cpp), and tar's remote-shell program for a
    //   host:file archive name (RSH, #1219). No child sets any of them
    //   itself. The MSBuild paths (MSBuildSDKsPath, MSBuildExtensionsPath,
    //   MSBUILD_EXE_PATH and the rest) are a list of their own below,
    //   matched without case (_msbuildNames). The Catalog's audit build
    //   and analyzer-list probe, the Lint build sandbox and the restore
    //   start through GateEnvironment's allowlist, which erases every
    //   inherited name, case variants included (#1219). Only these names go, never the whole
    //   DOTNET_ family: DOTNET_ROOT and the DOTNET_CLI_ names are what
    //   the children need to find and run dotnet. Keeping DOTNET_ROOT and
    //   DOTNET_ROOT_<ARCH> is a trust decision, not only a need: an
    //   apphost loads hostfxr from there, and the environment is the
    //   operator's. Names match exactly,
    //   with the case of the platform (none on Windows, exact elsewhere),
    //   as every other name of the class does.
    //   The profiler's path and the notification profilers' list are
    //   families of their own and go by prefix (_interpreterPrefixes
    //   below).
    private static readonly string[] _shellNames =
    [
        "BASH_ENV",
        "ENV",
    ];

    private static readonly string[] _interpreterNames =
    [
        "NODE_OPTIONS",
        "NODE_PATH",
        "CORECLR_PROFILER",
        "DOTNET_STARTUP_HOOKS",
        "DOTNET_ADDITIONAL_DEPS",
        "OPENSSL_CONF",
        "OPENSSL_ENGINES",
        "OPENSSL_MODULES",
        "CORECLR_ENABLE_PROFILING",
        "TAR_OPTIONS",
        "CORECLR_ENABLE_NOTIFICATION_PROFILERS",
        "DOTNET_SHARED_STORE",
        "DOTNET_ENABLE_PROFILING",
        "DOTNET_PROFILER",
        "DOTNET_ENABLE_NOTIFICATION_PROFILERS",
        "DOTNET_GCPath",
        "DOTNET_GCName",
        "DOTNET_JitName",
        "DOTNET_AltJitName",
        "DOTNET_DiagnosticPorts",
        "COMPlus_GCPath",
        "COMPlus_GCName",
        "COMPlus_JitName",
        "COMPlus_AltJitName",
        "COMPlus_DiagnosticPorts",
        "NUGET_PLUGIN_PATHS",
        "NUGET_NETCORE_PLUGIN_PATHS",
        "NUGET_NETFX_PLUGIN_PATHS",
        "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR",
        "DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR",
        "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER",
        "DOTNET_BUNDLE_EXTRACT_BASE_DIR",
        "RSH",
    ];

    // The locale's half (#1219): glibc loads the iconv modules GCONV_PATH
    // names and the locale data LOCPATH names into every child that
    // converts a charset or sets a locale, git and the rest alike, so a
    // module of the checkout runs before the child's own code. Both go
    // from every child, git or not: the git children have taken
    // GCONV_PATH since #952, LOCPATH joins it.
    private static readonly string[] _localeNames =
    [
        "GCONV_PATH",
        "LOCPATH",
    ];

    // The MSBuild redirections (#1219, ruling 5 of the 2026-11-08
    // regroup): MSBuild turns every environment variable into a property
    // and property names carry no case, so a planted
    // msbuildextensionspath redirects the build as MSBuildExtensionsPath
    // does. These names go WITHOUT case on every platform, unlike the
    // rest of the class: the SDK and extension paths the targets import
    // from (MSBuildSDKsPath, MSBuildExtensionsPath and its 32/64
    // spellings), the folder MSBuild loads extra SDK-resolver assemblies
    // from (MSBUILDADDITIONALSDKRESOLVERSFOLDER and its _NETCORE
    // spelling) and the MSBuild the dotnet CLI starts (MSBUILD_EXE_PATH).
    // The allowlist children (GateEnvironment.ApplyAllowlist) lose them
    // with the rest of the environment; this list serves the children
    // that keep the inherited environment (ApplyPath, StripInterpreter).
    private static readonly string[] _msbuildNames =
    [
        "MSBuildSDKsPath",
        "MSBuildExtensionsPath",
        "MSBuildExtensionsPath32",
        "MSBuildExtensionsPath64",
        "MSBUILDADDITIONALSDKRESOLVERSFOLDER",
        "MSBUILDADDITIONALSDKRESOLVERSFOLDER_NETCORE",
        "MSBUILD_EXE_PATH",
    ];

    // The prefixes the strip takes by prefix, one array per family, so
    // every path takes the families it takes: the git path takes the git
    // family and the loader family, the children that are not git take
    // the loader family and the profiler families — the interpreter
    // class's loader half and the profiler path and notification
    // profilers of its rest half (#1042).
    // - the git family (GIT_) and the exported functions of the shell
    //   (BASH_FUNC_): the git path's own.
    private static readonly string[] _gitPrefixes =
    [
        "GIT_",
    ];

    // - the exported functions of the shell (BASH_FUNC_<name>%%): a bash
    //   the child starts defines them before it runs anything. Every
    //   child takes the family, git or not (#1219): a dotnet build, tar
    //   and docker start shells too.
    private static readonly string[] _shellFunctionPrefixes =
    [
        "BASH_FUNC_",
    ];

    // - the loader family: DYLD_ (macOS's spelling of the same two) and
    //   LD_ name a library the loader loads into the child before the
    //   child's own code runs, so a library of the checkout is a program
    //   of the code under review. The family goes by prefix: no fixed
    //   list of names keeps up with what the loader reads.
    private static readonly string[] _loaderPrefixes =
    [
        "DYLD_",
        "LD_",
    ];

    // - the profiler family of the interpreter class's rest half
    //   (#1042's follow-up): CORECLR_PROFILER_PATH and every other name
    //   of that prefix (the runtime reads CORECLR_PROFILER_PATH_32 and
    //   CORECLR_PROFILER_PATH_64 beside it), and CORECLR_NOTIFICATION_PROFILERS
    //   with every other name of that prefix (its _32, _64, _ARM32 and
    //   _ARM64 forms), and their DOTNET_ spellings
    //   (DOTNET_PROFILER_PATH, DOTNET_NOTIFICATION_PROFILERS), name the profiler the
    //   runtime loads into the child before the application's own code
    //   runs, so a planted profiler is a program of the code under
    //   review. The family goes by prefix, the way the loader's half
    //   goes: no fixed list of names keeps up with what the runtime
    //   reads, and a name that merely contains or resembles one is not
    //   the family's. Only the children that are not git take it: the
    //   profiler is a word of the runtime, and a native git has no
    //   runtime.
    private static readonly string[] _interpreterPrefixes =
    [
        "CORECLR_PROFILER_PATH",
        "CORECLR_NOTIFICATION_PROFILERS",
        "DOTNET_PROFILER_PATH",
        "DOTNET_NOTIFICATION_PROFILERS",
    ];

    // The default for every git a gate starts: the shared environment of
    // ApplySharedEnvironment, GIT_ASKPASS of SetAskPass, the `-c` list of
    // SharedSettings in front of every argument, and
    // protocol.allow=never on top of it. GIT_NO_LAZY_FETCH is read only
    // by git 2.44 and newer, so the environment alone fails open on an
    // older git: a partial clone's promisor remote could still make a
    // local read of a missing object fetch it over that remote's
    // transport. protocol.allow=never is only the default policy, so the
    // pair alone does not stop every fetch — the GIT_ALLOW_PROTOCOL of
    // ApplySharedEnvironment does, and the pair stays as a further layer. The
    // `-c` settings are added in Apply and ApplyAllowingFetch alone:
    // ApplyEnvironment (jscpd, not git) adds none, because a non-git
    // child reads a leading `-c` as its own option (jscpd's `-c` is its
    // `--config`).
    public static void Apply(ProcessStartInfo startInfo, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        ApplySharedEnvironment(startInfo, repositoryRoot);
        RemoveConfigHome(startInfo);
        SetAskPass(startInfo);

        // Inserted at the very front, so every pair precedes the subcommand
        // however the caller ordered its own arguments, and precedes
        // anything added later. The once-only rule is per pair and exact
        // (InsertSetting below), so a second Apply on the same start info
        // inserts no pair twice.
        foreach (string setting in SharedSettings(startInfo))
        {
            InsertSetting(startInfo, setting);
        }

        // - protocol.allow=never: the default policy of every transport,
        //   ahead of every argument of the call.
        InsertSetting(startInfo, "protocol.allow=never");
    }

    // The one git that fetches on purpose: Catalog's CorpusRevision fetch,
    // which reads a named remote ref by design. It gets the same
    // environment and the same shared `-c` list as Apply — the fetch
    // reads the index and the config like any other git — all but
    // protocol.allow=never: the fetch needs its transports, and its
    // allow-list names https alone (below). Every other git start uses
    // Apply.
    public static void ApplyAllowingFetch(ProcessStartInfo startInfo, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        ApplySharedEnvironment(startInfo, repositoryRoot);
        RemoveConfigHome(startInfo);
        SetAskPass(startInfo);

        foreach (string setting in SharedSettings(startInfo))
        {
            InsertSetting(startInfo, setting);
        }

        // The operator's global config in $HOME is the fetch's own channel
        // for an https CA or proxy (#1446; the header says why it is safe):
        // the /dev/null of the shared environment is taken off again, and
        // RemoveConfigHome above has already taken XDG_CONFIG_HOME, so the
        // global config git reads is ~/.gitconfig and ~/.config/git/config
        // — and whatever they include (include.path, includeIf), which may
        // lie outside $HOME.
        _ = startInfo.Environment.Remove("GIT_CONFIG_GLOBAL");

        // The pair Apply puts on the command line is taken off again
        // here: this method promises a start without protocol.allow=never
        // (the fetch needs its transport, and the allow-list below is the
        // one that decides what it may dial), and a start that took Apply
        // first would keep the pair otherwise. The bounded runner does
        // not: it takes this method or Apply, never both (the transport
        // of the run picks the one), so the pair is here only for a start
        // that took Apply first on purpose. The taking off is this
        // method's own: nothing else may remove the pair of a start that
        // this method promised without it.
        RemoveProtocolDeny(startInfo);

        // Set after ApplySharedEnvironment, so it overwrites the empty
        // GIT_ALLOW_PROTOCOL that one leaves: GIT_ALLOW_PROTOCOL (git
        // 2.12+) names https alone — the corpus clones fetch from GitHub
        // over https — and the list overrides every
        // protocol.<name>.allow of the repository config, so a hostile
        // config cannot widen the fetch to ext, file or ssh.
        startInfo.Environment["GIT_ALLOW_PROTOCOL"] = "https";
    }

    // The pair of the default policy off a command line: the "-c" and the
    // setting that follow it, taken off as they were put on. Only that
    // exact pair goes — a value that merely equals the setting (a
    // pathspec, a message) is not a pair.
    private static void RemoveProtocolDeny(ProcessStartInfo startInfo)
    {
        IList<string> arguments = startInfo.ArgumentList;
        for (int i = 0; i + 1 < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], "-c", StringComparison.Ordinal)
                && string.Equals(arguments[i + 1], "protocol.allow=never", StringComparison.Ordinal))
            {
                arguments.RemoveAt(i + 1);
                arguments.RemoveAt(i);
                return;
            }
        }
    }

    // The user config directory out of a git child's environment (#1446):
    // git reads $XDG_CONFIG_HOME/git/ for its global config, its excludes
    // file and its attributes file, and that directory may lie outside the
    // read-only $HOME of the sandboxes. The git children take it, and so
    // does the gh reader's gh, which gets its own config directory as
    // GH_CONFIG_DIR first (ApplyGhEnvironment); the jscpd child keeps it
    // (the header says what that leaves).
    private static void RemoveConfigHome(ProcessStartInfo startInfo)
        => RemoveNames(startInfo, _configHomeNames);

    // The shared environment alone, for a child process that is not git:
    // the arch gate's jscpd. No git argument is added — a non-git child
    // reads a leading `-c` as its own option (jscpd's `-c` is its
    // `--config`) — but the environment is git's to share, because such a
    // child may start git itself: that git gets no transport either, and
    // no PATH entry of the repository it runs against (#921).
    //
    // The interpreter class goes with it (#1042): a child that is not git
    // reads the class as well — a node child loads the module its own
    // options name (NODE_OPTIONS) and searches the module path node
    // searches (NODE_PATH), the loader loads a library of the checkout
    // into the child (LD_PRELOAD, LD_LIBRARY_PATH and the rest of the
    // loader family), a shell sources the file BASH_ENV and ENV name, the
    // host loads the assembly DOTNET_STARTUP_HOOKS names, and the TLS
    // stack reads the config file and the engine directory OPENSSL_CONF
    // and OPENSSL_ENGINES name. The child must not inherit a planted
    // value of any of them, so the class goes: StripInterpreterClass
    // below, from the class's one list per half.
    //
    // The git children keep the behaviour #952 gave them (merged and
    // reviewed): they take the shell's half and the loader's half of the
    // class — the names #952 knew — and no other name of it.
    public static void ApplyEnvironment(ProcessStartInfo startInfo, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        ApplySharedEnvironment(startInfo, repositoryRoot);
        StripInterpreterClass(startInfo);
        SetConfigEnvironment(startInfo);
    }

    // The gh reader's gh (#912, #1446): the environment of ApplyEnvironment,
    // and then no user config directory for the git gh starts — a git
    // before 2.32 ignores GIT_CONFIG_GLOBAL and would read a planted
    // $XDG_CONFIG_HOME/git/config. gh keeps its own config (its login):
    // GH_CONFIG_DIR names the directory gh itself resolves (SetGhConfigDirectory),
    // set before XDG_CONFIG_HOME goes, so gh reads the same files as before.
    public static void ApplyGhEnvironment(ProcessStartInfo startInfo, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        ApplyEnvironment(startInfo, repositoryRoot);
        SetGhConfigDirectory(startInfo);
        RemoveConfigHome(startInfo);
    }

    // gh's own resolution of its config directory: a non-empty
    // GH_CONFIG_DIR wins, else a non-empty XDG_CONFIG_HOME gives
    // $XDG_CONFIG_HOME/gh, else gh's platform default (which reads no
    // XDG_CONFIG_HOME). Only the second case needs a word here: the first
    // is kept as it is, and the third is gh's own answer without one.
    private static void SetGhConfigDirectory(ProcessStartInfo startInfo)
    {
        if (startInfo.Environment.TryGetValue(GhConfigDirectoryName, out string? own) && !string.IsNullOrEmpty(own))
        {
            return;
        }

        if (!startInfo.Environment.TryGetValue("XDG_CONFIG_HOME", out string? configHome) || string.IsNullOrEmpty(configHome))
        {
            return;
        }

        startInfo.Environment[GhConfigDirectoryName] = Path.Join(configHome, "gh");
    }

    // The name gh reads its config directory from.
    private const string GhConfigDirectoryName = "GH_CONFIG_DIR";

    // The shared `-c` list for a child that starts git itself (the gh reader's
    // gh, jscpd): the settings travel as GIT_CONFIG_COUNT / GIT_CONFIG_KEY_<n> /
    // GIT_CONFIG_VALUE_<n>, the one channel that reaches the git under a non-git
    // child (a `-c` argument would be the child's own option). The same
    // SharedSettings list the git children get as `-c`, one source. Set after
    // the strip, which removed every inherited GIT_CONFIG_* word, so only the
    // gate's own pairs count.
    // Git reads GIT_CONFIG_COUNT only from 2.31 on: an older git ignores these
    // words, and the empty GIT_ALLOW_PROTOCOL still stops all transport there.
    private static void SetConfigEnvironment(ProcessStartInfo startInfo)
    {
        string[] settings = SharedSettings(startInfo);
        for (int i = 0; i < settings.Length; i++)
        {
            int separator = settings[i].IndexOf('=', StringComparison.Ordinal);
            string index = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            startInfo.Environment["GIT_CONFIG_KEY_" + index] = settings[i][..separator];
            startInfo.Environment["GIT_CONFIG_VALUE_" + index] = settings[i][(separator + 1)..];
        }

        startInfo.Environment["GIT_CONFIG_COUNT"] = settings.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // The shared environment of every child the gate starts: #952's strip
    // of the inherited variables and the gate's own values (the GIT_*
    // ones, the PATH of #921). The git children take it as it is — the
    // behaviour #952 gave them — and a child that is not git takes the
    // interpreter class on top of it (#1042).
    private static void ApplySharedEnvironment(ProcessStartInfo startInfo, string repositoryRoot)
    {
        StripInherited(startInfo);
        SetOwnEnvironment(startInfo, repositoryRoot);
    }

    // Every inherited variable whose name starts with GIT_ goes, and
    // with it the DYLD_, LD_ and BASH_FUNC_ prefixes — without case on
    // Windows, exactly everywhere else; the header's model paragraph
    // holds why each family goes and why the sweep is by prefix. The
    // shell's half of the interpreter class goes with them (BASH_ENV,
    // ENV): the names live in the class's list, so the children that are
    // not git take them from there too.
    private static void StripInherited(ProcessStartInfo startInfo)
    {
        StripPrefixes(startInfo, _gitPrefixes);
        StripPrefixes(startInfo, _shellFunctionPrefixes);
        StripPrefixes(startInfo, _loaderPrefixes);

        // The rest of the names carry no prefix the sweep above reaches,
        // so they go by exact name — the header's family list says
        // which and why.
        RemoveNames(startInfo, _strippedNames);
        RemoveNames(startInfo, _shellNames);
        RemoveNames(startInfo, _localeNames);
    }

    // The sweep of one prefix family: every inherited variable whose
    // name starts with one of the prefixes goes. The keys are collected
    // first and removed after: the dictionary is not edited while it is
    // enumerated. Environment names carry no case on Windows, so the
    // prefixes match without case there and exactly everywhere else.
    private static void StripPrefixes(ProcessStartInfo startInfo, string[] prefixes)
    {
        StringComparison prefixComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        List<string> inherited = [];
        foreach (string key in startInfo.Environment.Keys)
        {
            foreach (string prefix in prefixes)
            {
                if (key.StartsWith(prefix, prefixComparison))
                {
                    inherited.Add(key);
                    break;
                }
            }
        }

        foreach (string key in inherited)
        {
            _ = startInfo.Environment.Remove(key);
        }
    }

    // The names of one list go by exact name: the key is removed from the
    // child's own environment, so nothing inherited of that list survives.
    private static void RemoveNames(ProcessStartInfo startInfo, string[] names)
    {
        foreach (string name in names)
        {
            _ = startInfo.Environment.Remove(name);
        }
    }

    // The PATH of a child the gate starts outside any sandbox, for
    // children that look programs up themselves (#951): tar may call
    // gzip by name, a dotnet build calls tools by name. The same rule
    // SetOwnEnvironment holds git's children to (#921), one copy of it:
    // GitExecutable.SafePath of the repository root, with the same
    // last-resort answer — never left empty, whose one empty entry is
    // the cwd, the checkout.
    //
    // The interpreter class goes too (#1042): these children are not
    // git, and they read the class as well — a dotnet build runs the
    // shell of a target (BASH_ENV, ENV), the loader loads a library of
    // the checkout into the child (LD_PRELOAD, LD_LIBRARY_PATH and the
    // rest of the loader family), a node child loads the module its
    // options name (NODE_OPTIONS, NODE_PATH), the host loads the
    // assembly DOTNET_STARTUP_HOOKS names, and the TLS stack of a
    // restore reads the config file and the engine directory
    // OPENSSL_CONF and OPENSSL_ENGINES name. The class's rule, the
    // class's names, one list per name or prefix family: the strip is
    // StripInterpreterClass below. What else these children inherit is the
    // gate's own business (#1086's follow-up: the rest of the environment
    // still reaches them wholesale).
    public static void ApplyPath(ProcessStartInfo startInfo, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        StripInterpreterClass(startInfo);
        SetPath(startInfo, repositoryRoot);
    }

    // The strip alone, for a child whose PATH is deliberately left as
    // inherited (the NuGet folder probe, the Stryker tool install, the
    // test host, and the bubblewrap probe of the test gate; the Stryker
    // run has a repository root and takes ApplyPath, #1219; the test
    // host's request does carry a repository root, but the tests need the
    // host's tools on PATH): the interpreter class goes from the child's own
    // environment, nothing else is touched, so the variables the caller
    // sets afterwards stay (#1042).
    public static void StripInterpreter(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        StripInterpreterClass(startInfo);
    }

    // The interpreter class out of a child's environment (#1042): the
    // loader's half and the profiler family of the rest by prefix, the
    // shell's half and the rest of the names by exact name. The same
    // class the git children take, from the same lists — the git path
    // takes the shell's half and the loader's half, this takes all
    // three.
    private static void StripInterpreterClass(ProcessStartInfo startInfo)
    {
        StripPrefixes(startInfo, _loaderPrefixes);
        StripPrefixes(startInfo, _interpreterPrefixes);
        StripPrefixes(startInfo, _shellFunctionPrefixes);
        RemoveNames(startInfo, _shellNames);
        RemoveNames(startInfo, _interpreterNames);
        RemoveNames(startInfo, _localeNames);
        RemoveNamesIgnoringCase(startInfo, _msbuildNames);
    }

    // The names of one list go whatever their case (the MSBuild
    // redirections: MSBuild property names carry no case). The keys are
    // collected first and removed after, as StripPrefixes does.
    private static void RemoveNamesIgnoringCase(ProcessStartInfo startInfo, string[] names)
    {
        List<string> inherited = [];
        foreach (string key in startInfo.Environment.Keys)
        {
            if (Array.Exists(names, name => string.Equals(key, name, StringComparison.OrdinalIgnoreCase)))
            {
                inherited.Add(key);
            }
        }

        foreach (string key in inherited)
        {
            _ = startInfo.Environment.Remove(key);
        }
    }

    // The environment's own values, as the name and the value of each,
    // set in the table's order by SetOwnEnvironment after the strip, so nothing
    // inherited overrides them, and before any caller's own GIT_*
    // value, which survives as set:
    // - GIT_NO_LAZY_FETCH: a partial clone's config (extensions.partialClone,
    //   a promisor remote, core.sshCommand) would make a local read of a
    //   missing object run that command; the read fails instead (git 2.44+).
    // - GIT_NO_REPLACE_OBJECTS: a refs/replace/<X> in the checkout would make
    //   git answer with another object's content when X is read; replace
    //   refs are ignored.
    // - GIT_TERMINAL_PROMPT: no credential prompt can block the run; a git
    //   that would ask fails instead.
    // - GIT_ALLOW_PROTOCOL (git 2.12+): as an empty list it names no
    //   protocol, so no hostile protocol.<name>.allow re-allows a
    //   transport — even one a non-git child's git starts; only
    //   ApplyAllowingFetch narrows it, to https.
    // - GIT_PROTOCOL_FROM_USER=0: the transport counts as not asked for
    //   by the operator, so protocol.<name>.allow=user re-allows none.
    // - GIT_CONFIG_GLOBAL=/dev/null and GIT_CONFIG_NOSYSTEM=1 (#1446): no
    //   global and no system config file, so no config the sandboxed code
    //   could write outside $HOME reaches the host's git; the header says
    //   why. /dev/null on Windows too: git for Windows maps it to NUL.
    private static readonly KeyValuePair<string, string>[] _ownVariables =
    [
        new("GIT_CONFIG_GLOBAL", "/dev/null"),
        new("GIT_CONFIG_NOSYSTEM", "1"),
        new("GIT_NO_LAZY_FETCH", "1"),
        new("GIT_NO_REPLACE_OBJECTS", "1"),
        new("GIT_TERMINAL_PROMPT", "0"),
        new("GIT_ALLOW_PROTOCOL", string.Empty),
        new("GIT_PROTOCOL_FROM_USER", "0"),
    ];

    // The fixed variables of the table above, then the child's PATH.
    private static void SetOwnEnvironment(ProcessStartInfo startInfo, string repositoryRoot)
    {
        foreach (KeyValuePair<string, string> variable in _ownVariables)
        {
            startInfo.Environment[variable.Key] = variable.Value;
        }

        SetPath(startInfo, repositoryRoot);
    }

    // The child's PATH, the one block the shared environment's children
    // and ApplyPath's (#951) share: it carries no entry of the code under
    // review (#921) — git resolves some programs by name on it, a
    // credential helper or a pager named without a path in a config, any
    // key that joins them later — so an empty entry, a relative one or
    // one at or below the current directory or the repository root would
    // run a `true` committed in the checkout. SafePath drops them by
    // Resolve's own rules. A PATH that filters to empty — the host PATH
    // unset or empty, or every entry of it dropped — is not left that
    // way either: a PATH of "" is one empty entry, the cwd — the
    // checkout. An unset PATH a GIT child would itself replace with
    // git's own setup_path (<exec-path>:/usr/bin:/bin), but the gate
    // starts NON-git children too — the arch gate's jscpd and node, and
    // an sh -c under them — and there the shell's built-in default
    // applies, which on upstream bash ends in `.`: the checkout again.
    // So SafePath first answers a fixed trusted fallback filtered by the
    // same rules, and the last resort — an answer empty even then: a
    // read that threw, or a repository holding every fallback entry — is
    // a sentinel, not removal: on non-Windows PATH becomes /dev/null, a
    // non-directory to search, so every by-name lookup fails with
    // ENOTDIR, none ever searches `.`, and nothing depends on a shell's
    // compiled-in default. Windows keeps the removal: it has no
    // /dev/null.
    private static void SetPath(ProcessStartInfo startInfo, string repositoryRoot)
    {
        string safePath = GitExecutable.SafePath(repositoryRoot);
        if (safePath.Length is not 0)
        {
            startInfo.Environment["PATH"] = safePath;
        }
        else if (OperatingSystem.IsWindows())
        {
            _ = startInfo.Environment.Remove("PATH");
        }
        else
        {
            startInfo.Environment["PATH"] = "/dev/null";
        }
    }

    // The one `-c` list every git a gate starts carries, whichever of
    // Apply or ApplyAllowingFetch it goes through: the fetch reads the
    // index and the config like any other git, so it gets the list too
    // (F0 holds there as well). Every entry closes a config key that
    // would otherwise run a command of the code under review; the
    // comment on each group names the command.
    private static string[] SharedSettings(ProcessStartInfo startInfo)
    {
        // Every caller sets the full path of the git executable before it
        // calls Apply or ApplyAllowingFetch; the hooksPath entry needs it.
        if (string.IsNullOrEmpty(startInfo.FileName))
        {
            throw new ArgumentException(
                "the child's executable path must be set before the environment is applied", nameof(startInfo));
        }

        return
        [
            .. _sharedSettingPairs.Select(pair => pair.Key == HooksPathKey
                ? $"{pair.Key}={startInfo.FileName}"
                : $"{pair.Key}={pair.Value}"),
        ];
    }

    // The key of the one shared setting whose value is not fixed: the
    // hooks path is the git executable itself, so the value is written
    // in when the list is built.
    internal const string HooksPathKey = "core.hooksPath";

    // The shared list of every git a gate starts, as the key and the
    // value of each: the pairs that close a config key of the code
    // under review. The hooks path is among them with an empty value -
    // its own value is the git's path, written in when the list is
    // built - and it is the one pair a caller's own word replaces (the
    // temp-index call points it at an empty directory of its own).
    private static readonly KeyValuePair<string, string>[] _sharedSettingPairs =
    [
        // F0: a core.fsmonitor of the config would run its command, or its daemon, when git reads the index.
        new("core.fsmonitor", "false"),

        // F1: a core.hooksPath of the config would point at hooks of the code under review, and git runs them
        // (post-index-change on every index write). The value is the git executable itself — a FILE, and no
        // hook path resolves under a file on any OS; not the empty value, which would make git look for hooks
        // at the filesystem root (on Windows the drive root, often user-writable) and run a planted one there.
        // GitChanges' temp-index call adds its own later `-c core.hooksPath=<empty directory>`; a later `-c`
        // wins, and that value is this code's own, so it is fine.
        new(HooksPathKey, string.Empty),

        // F2: a log.showSignature of the config would make git verify a signature while it prints a commit,
        // running the gpg.<x>.program the config names; the show off and the programs empty, nothing runs.
        new("log.showSignature", "false"),
        new("gpg.program", string.Empty),
        new("gpg.ssh.program", string.Empty),
        new("gpg.x509.program", string.Empty),

        // F3: a diff.submodule of log or diff would summarize a changed submodule through the submodule's own
        // machinery and config; short pins the plain gitlink comparison.
        new("diff.submodule", "short"),

        // F4: a credential.helper of the config would run when git is asked for credentials; empty clears the list.
        new("credential.helper", string.Empty),

        // F5: a core.alternateRefsCommand of the config would run when git reads an alternate's refs; the
        // forced `exit 0 #` runs the shell builtin `exit` alone — no PATH lookup by git itself, which
        // GitExecutable's exclusions never see, so `true` would run a planted one (R-005) — and the `#`
        // comments out the path of the alternate that git appends to the command.
        new("core.alternateRefsCommand", "exit 0 #"),

        // F6: a maintenance.auto or gc.auto of the config would run an automatic maintenance or gc after a
        // command, and that runs the repository's pre-auto-gc hook; both off.
        new("maintenance.auto", "false"),
        new("gc.auto", "0"),

        // A core.askPass of the config would run where git asks for credentials (a 401 on the fetch); the
        // empty value names none — and the GIT_ASKPASS of SetAskPass wins over it anyway.
        new("core.askPass", string.Empty),

        // F7 (#1446): the defaults of core.excludesFile and core.attributesFile are $XDG_CONFIG_HOME/git/ignore
        // and .../attributes (or $HOME/.config/git/...), read whatever GIT_CONFIG_GLOBAL says, and a directory
        // outside $HOME is writable to the sandboxed code: a planted ignore hides an untracked file from the
        // change set, a planted attributes file names a diff driver or a filter. The empty value names no file.
        new("core.excludesFile", string.Empty),
        new("core.attributesFile", string.Empty),
    ];

    // The shared settings of a git run, as the key and the value of
    // each: the pairs the shared list sets, so the bounded runner can
    // tell a caller whose own setting would undo one of them
    // (BoundedGit). The hooks path is not among them: its value is the
    // git's own path, and it is the one pair a caller's own word
    // replaces (the temp-index call points it at an empty directory of
    // its own, so no hook of the checkout runs).
    internal static readonly IReadOnlyList<KeyValuePair<string, string>> SharedSettingPairs =
        [.. _sharedSettingPairs.Where(pair => pair.Key != HooksPathKey)];

    // GIT_ASKPASS names the program git runs where a prompt would be, and
    // it wins over every other askpass word: core.askPass of the
    // repository config and SSH_ASKPASS of the environment. It is set to
    // the empty string: git runs no askpass then and fails with "terminal
    // prompts disabled" — a 401 on the https fetch still makes git ask,
    // and GIT_TERMINAL_PROMPT=0 stops the terminal prompt, not the
    // askpass program. Not `true`: git looks that up on PATH itself, a
    // lookup GitExecutable's exclusions never see, so a planted one would
    // run (R-005). A git that reads the empty value as unset falls back
    // to core.askPass — forced empty in the shared list — and to
    // SSH_ASKPASS, which the shared environment has stripped: nothing runs
    // either way. Set after the shared environment's strip and removals, so no
    // inherited value survives.
    private static void SetAskPass(ProcessStartInfo startInfo)
        => startInfo.Environment["GIT_ASKPASS"] = string.Empty;

    // Inserts the `-c <setting>` pair, but only when that exact pair —
    // a `-c` entry followed by the setting entry — is not already in the
    // argument list: a second Apply on the same start info must not
    // insert a pair twice. The comparison is of consecutive entries,
    // so a value that merely equals the setting (a pathspec, a pattern)
    // is not mistaken for the pair.
    //
    // The shared pass puts its pair at the very front (in front of every
    // argument, and in front of anything added later); a caller of the
    // bounded runner puts its pair behind the pairs that are already
    // there (InsertSettingBehindShared below).
    private static void InsertSetting(ProcessStartInfo startInfo, string setting, bool atFront)
    {
        IList<string> arguments = startInfo.ArgumentList;
        for (int i = 0; i + 1 < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], "-c", StringComparison.Ordinal)
                && string.Equals(arguments[i + 1], setting, StringComparison.Ordinal))
            {
                return;
            }
        }

        int at = atFront ? 0 : EndOfSettings(arguments);
        arguments.Insert(at, setting);
        arguments.Insert(at, "-c");
    }

    // The shared pass's own pair: at the very front of the argument
    // list, so every pair precedes the subcommand however the caller
    // ordered its own arguments, and precedes anything added later.
    private static void InsertSetting(ProcessStartInfo startInfo, string setting)
        => InsertSetting(startInfo, setting, atFront: true);

    // The pair of a caller of the bounded runner (the `-c` settings of
    // GitRunOptions.ExtraConfig): behind the shared settings and ahead
    // of the subcommand, so a pair of the caller's wins over a key both
    // name — the last `-c` wins, and the caller's is the later one —
    // while the shared list stays in front of every argument. The pair
    // goes at the end of the leading `-c` run, which is the shared list
    // at that point.
    internal static void InsertSettingBehindShared(ProcessStartInfo startInfo, string setting)
        => InsertSetting(startInfo, setting, atFront: false);

    // The end of the leading `-c` run: the pairs in front of the
    // subcommand, and nothing else — a value that is not a pair (a
    // pathspec, a subcommand) ends the run.
    private static int EndOfSettings(IList<string> arguments)
    {
        int end = 0;
        while (end + 1 < arguments.Count && string.Equals(arguments[end], "-c", StringComparison.Ordinal))
        {
            end += 2;
        }

        return end;
    }
}
