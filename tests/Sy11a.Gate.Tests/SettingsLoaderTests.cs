using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

public sealed class SettingsLoaderTests
{
    public static IEnumerable<TheoryDataRow<string, string, string>> AMissingFile_GivesTheDefaultsRows()
    {
        return SettingsTestKit.Rows3(
        """
            int ~> sessionBudgetBytes.claude ~> 32768
            bool ~> autoFlag ~> null
            bool ~> strict ~> False
            choice ~> mode ~> warn
            path ~> knowledgeRoot ~> null
            pairs ~> pairs ~> 
            isset ~> ignore ~> False
        """);
    }

    [Theory]
    [MemberData(nameof(AMissingFile_GivesTheDefaultsRows))]
    public void AMissingFile_GivesTheDefaults(string getter, string key, string expected)
    {
        SettingsLoadResult result = SettingsTestKit.Load(json: null);

        Assert.False(result.IsError);
        Assert.Empty(result.Settings!.Deviations);
        Assert.Equal(expected, SettingsTestKit.Describe(result.Settings, getter, key));
    }

    public static IEnumerable<TheoryDataRow<string>> AnEnvelopeWithoutSettings_GivesTheDefaultsRows()
    {
        return SettingsTestKit.Rows1(
        """
            {"schemaVersion": 1}
            {"$schema": "https://x/y.json", "schemaVersion": 1, "docs": {}}
            {"schemaVersion": 1, "git": {"anything": [1, {"x": null}], "strict": "no"}, "docs": {}}
        """);
    }

    [Theory]
    [MemberData(nameof(AnEnvelopeWithoutSettings_GivesTheDefaultsRows))]
    public void AnEnvelopeWithoutSettings_GivesTheDefaults(string json)
        => Assert.Empty(SettingsTestKit.Ok(json).Deviations);

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(InvalidDataException))]
    [InlineData(typeof(FileNotFoundException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void AViewThatFailsToRead_GivesOneErrorOfTheFile(Type failure)
    {
        Exception exception = (Exception)Activator.CreateInstance(failure, "boom")!;

        SettingsLoadResult result = SettingsLoader.Load(
            new FakeSettingsRepository(file: null, failure: exception),
            SettingsTestKit.DocsSection());

        Assert.Equal("$", SettingsTestKit.Paths(result));
    }

    [Fact]
    public void ANullView_IsRefused()
        => Assert.Throws<ArgumentNullException>(() => SettingsLoader.Load((ISettingsRepository)null!, SettingsTestKit.DocsSection()));

    public static IEnumerable<TheoryDataRow<string, string>> AnInvalidEnvelope_ReportsOneErrorAtItsPathRows()
    {
        return SettingsTestKit.Rows2(
        """
            { ~> $
            [] ~> $
            1 ~> $
            "x" ~> $
            null ~> $
            true ~> $
            {\n // hello\n "schemaVersion": 1} ~> $
            {"schemaVersion": 1,} ~> $
            {"schemaVersion": 1, "schemaVersion": 1} ~> schemaVersion
            {"schemaVersion": 1, "docs": {"strict": true, "strict": false}} ~> docs.strict
            {} ~> $
            {"docs": {}} ~> $
            {"schemaVersion": 2} ~> $
            {"schemaVersion": 1.0} ~> $
            {"schemaVersion": 1.5} ~> $
            {"schemaVersion": "1"} ~> $
            {"schemaVersion": null} ~> $
            {"schemaVersion": true} ~> $
            {"$schema": 5, "schemaVersion": 1} ~> $
            {"schemaVersion": 2, "docs": {"strict": 1, "nope": 1}} ~> $
            {"docs": {"strict": 1}} ~> $
            {"schemaVersion": 1, "lint": {}} ~> lint
            {"schemaVersion": 1, "Docs": {}} ~> Docs
            {"schemaVersion": 1, "a.b": 1} ~> a.b
            {"schemaVersion": 1, "git": [1]} ~> git
            {"schemaVersion": 1, "docs": [1]} ~> docs
        """);
    }

    [Theory]
    [MemberData(nameof(AnInvalidEnvelope_ReportsOneErrorAtItsPathRows))]
    public void AnInvalidEnvelope_ReportsOneErrorAtItsPath(string json, string path)
        => Assert.Equal(path, SettingsTestKit.Single(json).Path);

    public static IEnumerable<TheoryDataRow<string, string>> ARepeatedKey_IsNamedAtItsPathRows()
    {
        return SettingsTestKit.Rows2(
        """
            {"schemaVersion": 1, "schemaVersion": 1} ~> schemaVersion
            {"schemaVersion": 1, "docs": {}, "docs": {}} ~> docs
            {"schemaVersion": 1, "docs": {"strict": true, "strict": false}} ~> docs.strict
            {"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 2000, "claude": 3000}}} ~> docs.sessionBudgetBytes.claude
            {"schemaVersion": 1, "docs": {"limits": {"agentsMd": {"lines": 100, "bytes": 9000}, "agentsMd": {"lines": 100, "bytes": 9000}}}} ~> docs.limits.agentsMd
        """);
    }

    [Theory]
    [MemberData(nameof(ARepeatedKey_IsNamedAtItsPathRows))]
    public void ARepeatedKey_IsNamedAtItsPath(string json, string path)
    {
        SettingsError error = SettingsTestKit.Single(json);

        Assert.Equal(path, error.Path);
        Assert.Contains("is repeated", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not valid JSON", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARepeatedKeyInASectionOfAnotherGate_StaysTheStrictParseError()
    {
        Assert.Contains(
            "not valid JSON",
            SettingsTestKit.Single("{\"schemaVersion\": 1, \"git\": {\"a\": 1, \"a\": 2}}").Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void AViewThatFailsToCheckAPath_ReportsItAtTheKeyOfTheSetting(Type failure)
    {
        Exception exception = (Exception)Activator.CreateInstance(failure, "boom")!;

        SettingsLoadResult result = SettingsLoader.Load(
            new FakeSettingsRepository(SettingsTestKit.Docs("\"knowledgeRoot\": \"kb\""), existsFailure: exception),
            SettingsTestKit.DocsSection());

        SettingsTestKit.AssertSingleError(result, "docs.knowledgeRoot", "could not be checked");
    }

    [Fact]
    public void AViewThatFailsToCheckAPairPath_ReportsItAtTheKeyOfTheSetting()
    {
        SettingsLoadResult result = SettingsLoader.Load(
            new FakeSettingsRepository(SettingsTestKit.Docs("\"pairs\": [[\"a\", \"b\"]]"), existsFailure: new IOException("boom")),
            SettingsTestKit.DocsSection());

        Assert.Equal(2, result.Errors.Count);
        Assert.All(result.Errors, error => Assert.Equal("docs.pairs", error.Path));
        Assert.All(result.Errors, error => Assert.Contains("could not be checked", error.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void ANumberBeyondInt32_GetsTheCeilingMessage()
    {
        Assert.Contains(
            "no ceiling above its default",
            SettingsTestKit.Single(SettingsTestKit.Docs("\"skillMdLines\": 99999999999")).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ANegativeNumberBeyondInt32_GetsTheRangeMessage()
    {
        Assert.Contains(
            "inclusive",
            SettingsTestKit.Single(SettingsTestKit.Docs("\"skillMdLines\": -99999999999")).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void TheCeilingMessage_NamesTheReferenceOfTheDeclarationOnlyWhenItHasOne()
    {
        string without = SettingsTestKit.Single(SettingsTestKit.Docs("\"skillMdLines\": 501")).Message;
        SettingsSection section = new(
            "docs",
            [new IntSetting("lines", "lines", unit: null, defaultValue: 5, min: 1, max: 5, reference: "spec R-999")]);
        SettingsLoadResult with = SettingsLoader.Load(
            new FakeSettingsRepository("{\"schemaVersion\": 1, \"docs\": {\"lines\": 6}}"),
            section);

        Assert.DoesNotContain("R-041", without, StringComparison.Ordinal);
        Assert.Contains("(spec R-999)", Assert.Single(with.Errors).Message, StringComparison.Ordinal);
    }

    public static IEnumerable<TheoryDataRow<string, string>> AnInvalidSetting_ReportsOneErrorAtItsPathRows()
    {
        return SettingsTestKit.Rows2(
        """
            "a.b": 1 ~> docs.a.b
            "sessionBudgetBytes.claude": 40000 ~> docs.sessionBudgetBytes.claude
            "sessionBudgetBytes": {"a.b": 1} ~> docs.sessionBudgetBytes.a.b
            "nope": 1 ~> docs.nope
            "sessionBudgetBytes": {"zz": 1} ~> docs.sessionBudgetBytes.zz
            "strict": {"x": 1} ~> docs.strict
            "sessionBudgetBytes": 5 ~> docs.sessionBudgetBytes
            "limits": {"agentsMd": {"lines": 100}} ~> docs.limits.agentsMd
        """);
    }

    [Theory]
    [MemberData(nameof(AnInvalidSetting_ReportsOneErrorAtItsPathRows))]
    public void AnInvalidSetting_ReportsOneErrorAtItsPath(string members, string path)
        => Assert.Equal(path, SettingsTestKit.Single(SettingsTestKit.Docs(members)).Path);

    public static IEnumerable<TheoryDataRow<string, string>> AnInvalidValue_IsAnErrorAtItsKeyRows()
    {
        return SettingsTestKit.ExpandedRows(
        """
            skillMdLines ~> 501 ;; 9
            strict ~> "yes" ;; 1 ;; null ;; []
            mode ~> "other" ;; "Warn" ;; 1 ;; null
            knowledgeRoot ~> "missing" ;; "KB"
            freePath ~> 5 ;; "/x" ;; "\\x" ;; "C:/x" ;; "a/../b" ;; ".." ;; "./a" ;; "a//b" ;; "a/" ;; "a\\b" ;; "" ;; "a " ;; "a./b"
            ignore ~> ["a", 1] ;; ["a", ""] ;; [null] ;; "a" ;; {}
            extraPaths ~> ["/x"] ;; ["a/../b"] ;; ["ok", "a\\b"] ;; [""]
            pairs ~> [["a"]] ;; [["a", "a/b", "x"]] ;; [["a", "missing"]] ;; [["missing", "a"]] ;; [["a", 1]] ;; ["a"] ;; [["a", "/x"]] ;; {}
        """);
    }

    [Theory]
    [MemberData(nameof(AnInvalidValue_IsAnErrorAtItsKeyRows))]
    public void AnInvalidValue_IsAnErrorAtItsKey(string key, string value)
        => Assert.Equal("docs." + key, SettingsTestKit.Single(SettingsTestKit.Docs("\"" + key + "\": " + value)).Path);

    public static IEnumerable<TheoryDataRow<string>> ABadBudget_ReportsOneErrorAtItsPathRows()
    {
        return SettingsTestKit.Rows1(
        """
            40000.5
            40000.0
            4e4
            "40000"
            true
            null
            99999999999
            1023
            -1
            65537
            70000
        """);
    }

    [Theory]
    [MemberData(nameof(ABadBudget_ReportsOneErrorAtItsPathRows))]
    public void ABadBudget_ReportsOneErrorAtItsPath(string value)
    {
        string members = "\"sessionBudgetBytes\": {\"claude\": " + value + "}";

        Assert.Equal("docs.sessionBudgetBytes.claude", SettingsTestKit.Single(SettingsTestKit.Docs(members)).Path);
    }

    public static IEnumerable<TheoryDataRow<string, string>> TheMessage_SaysWhatMattersRows()
    {
        return SettingsTestKit.Rows2(
        """
            {\n  "schemaVersion": 1,\n  oops\n} ~> line 3
            {"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 65537}}} ~> 65536
            {"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 70000}}} ~> 65536
            {"schemaVersion": 1, "docs": {"skillMdLines": 501}} ~> no ceiling above its default
            {"schemaVersion": 1, "docs": {"limits": {"agentsMd": {"lines": 100}}}} ~> bytes
        """);
    }

    [Theory]
    [MemberData(nameof(TheMessage_SaysWhatMattersRows))]
    public void TheMessage_SaysWhatMatters(string json, string fragment)
        => Assert.Contains(fragment, SettingsTestKit.Single(json).Message, StringComparison.Ordinal);

    public static IEnumerable<TheoryDataRow<string, string, string, string>> AValidValue_IsReadUnderBothKeyFormsRows()
    {
        return SettingsTestKit.Rows4(
        """
            "sessionBudgetBytes": {"claude": 1024} ~> int ~> sessionBudgetBytes.claude ~> 1024
            "sessionBudgetBytes": {"claude": 65536} ~> int ~> docs.sessionBudgetBytes.claude ~> 65536
            "skillMdLines": 300 ~> int ~> skillMdLines ~> 300
            "limits": {} ~> int ~> limits.agentsMd.lines ~> 200
            "limits": {"agentsMd": {"lines": 100, "bytes": 9000}} ~> int ~> docs.limits.agentsMd.bytes ~> 9000
            "strict": true ~> bool ~> docs.strict ~> True
            "autoFlag": false ~> bool ~> autoFlag ~> False
            "mode": "block" ~> choice ~> mode ~> block
            "freePath": "nowhere" ~> path ~> freePath ~> nowhere
            "knowledgeRoot": "kb" ~> path ~> docs.knowledgeRoot ~> kb
            "ignore": ["**/*.md", "a/../b"] ~> strings ~> ignore ~> **/*.md,a/../b
            "extraPaths": ["p/q"] ~> strings ~> docs.extraPaths ~> p/q
            "pairs": [["a", "a/b"], ["x", "a"]] ~> pairs ~> pairs ~> a>a/b;x>a
        """);
    }

    [Theory]
    [MemberData(nameof(AValidValue_IsReadUnderBothKeyFormsRows))]
    public void AValidValue_IsReadUnderBothKeyForms(string members, string getter, string key, string expected)
    {
        GateSettings settings = SettingsTestKit.Ok(SettingsTestKit.Docs(members));

        Assert.Equal(expected, SettingsTestKit.Describe(settings, getter, key));
    }

    public static IEnumerable<TheoryDataRow<string, string>> AGetterOfAnUndeclaredKeyOrAnotherKind_IsRefusedRows()
    {
        return SettingsTestKit.Rows2(
        """
            int ~> nope
            bool ~> docs.nope
            choice ~> sessionBudgetBytes
            path ~> git.strict
            isset ~> nope
            strings ~> nope
            pairs ~> nope
            int ~> strict
            bool ~> mode
            choice ~> strict
            path ~> ignore
            strings ~> pairs
            pairs ~> ignore
        """);
    }

    [Theory]
    [MemberData(nameof(AGetterOfAnUndeclaredKeyOrAnotherKind_IsRefusedRows))]
    public void AGetterOfAnUndeclaredKeyOrAnotherKind_IsRefused(string getter, string key)
    {
        GateSettings settings = SettingsTestKit.Ok("""{"schemaVersion": 1}""");

        _ = Assert.Throws<ArgumentException>(() => SettingsTestKit.Describe(settings, getter, key));
    }

    [Fact]
    public void IsSet_DistinguishesAnAbsentListFromAnEmptyOne()
    {
        GateSettings empty = SettingsTestKit.Ok(SettingsTestKit.Docs("\"ignore\": []"));
        GateSettings absent = SettingsTestKit.Ok(SettingsTestKit.Docs(string.Empty));

        Assert.Equal([true, true, false], [empty.IsSet("ignore"), empty.IsSet("docs.ignore"), absent.IsSet("ignore")]);
    }

    [Fact]
    public void AnEmptyWholeObject_ReportsEveryMissingMember()
    {
        SettingsLoadResult result = SettingsTestKit.Load(SettingsTestKit.Docs("\"limits\": {\"agentsMd\": {}}"));

        Assert.Equal("docs.limits.agentsMd,docs.limits.agentsMd", SettingsTestKit.Paths(result));
    }

    public static IEnumerable<TheoryDataRow<string>> AnOptionalMemberMayBeAbsentRows()
    {
        return SettingsTestKit.Rows1(
        """
            "w": {"a": true, "b": false}
            "w": {"a": true, "b": false, "opt": true}
            "w": {"a": true, "b": false, "o": {"x": true, "y": false}}
            "w": {"a": true, "b": false, "opt": false, "o": {"x": false, "y": true}}
        """);
    }

    [Theory]
    [MemberData(nameof(AnOptionalMemberMayBeAbsentRows))]
    public void AnOptionalMemberOfAGivenWholeObject_MayBeAbsentOrWhole(string members)
    {
        SettingsLoadResult result = SettingsTestKit.LoadOptional(members);

        Assert.False(result.IsError, SettingsTestKit.Paths(result));
    }

    [Fact]
    public void AGivenOptionalMember_IsRead()
    {
        GateSettings settings = SettingsTestKit.LoadOptional("\"w\": {\"a\": true, \"b\": true, \"opt\": true}").Settings!;

        Assert.True(settings.IsSet("w.opt"));
        Assert.True(settings.GetBool("w.opt"));
    }

    [Fact]
    public void AnOptionalMemberOfTheWrongType_IsATypeError()
    {
        SettingsLoadResult result = SettingsTestKit.LoadOptional("\"w\": {\"a\": true, \"b\": true, \"opt\": 1}");

        SettingsTestKit.AssertSingleError(result, "docs.w.opt", "The key 'w.opt' must be true or false.");
    }

    [Fact]
    public void AMissingRequiredMember_NextToAnOptionalOne_IsStillReported()
    {
        SettingsLoadResult result = SettingsTestKit.LoadOptional("\"w\": {\"b\": true}");

        SettingsTestKit.AssertSingleError(result, "docs.w", "The object 'w' must give 'a' when it is present");
    }

    [Fact]
    public void AnUnknownMemberOfAWholeObject_IsStillAnError()
    {
        SettingsLoadResult result = SettingsTestKit.LoadOptional("\"w\": {\"a\": true, \"b\": true, \"zzz\": true}");

        SettingsTestKit.AssertSingleError(result, "docs.w.zzz", "The key 'w.zzz' is unknown.");
    }

    [Fact]
    public void AnOptionalObjectMemberGivenInPart_ReportsTheMissingLeaf()
    {
        SettingsLoadResult result = SettingsTestKit.LoadOptional("\"w\": {\"a\": true, \"b\": true, \"o\": {\"x\": true}}");

        SettingsTestKit.AssertSingleError(result, "docs.w", "The object 'w' must give 'o.y' when it is present");
    }

    // #1051: an optional object member written as an empty object is present; each required leaf below it is an error at its own key path.
    [Fact]
    public void AnOptionalObjectMemberGivenAsAnEmptyObject_IsPresent_AndEachMissingLeafIsAnError()
    {
        SettingsLoadResult result = SettingsTestKit.LoadOptional("\"w\": {\"a\": true, \"b\": true, \"o\": {}}");

        Assert.Equal("docs.w.o.x,docs.w.o.y", SettingsTestKit.Paths(result));
        Assert.All(result.Errors, error => Assert.Contains("The object 'o' must give '", error.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void AnEmptyOptionalObject_WhoseMembersAreAllOptional_IsNoError()
    {
        SettingsSection section = SettingsTestKit.BoolSection(["w.a", "w.n.p", "w.n.q"], ["w"], ["w.n", "w.n.p", "w.n.q"]);

        SettingsLoadResult result = SettingsLoader.Load(
            new FakeSettingsRepository(SettingsTestKit.Docs("\"w\": {\"a\": true, \"n\": {}}")), section);

        Assert.False(result.IsError, SettingsTestKit.Paths(result));
    }

    [Fact]
    public void AnAbsentOptionalObjectMember_IsStillNoError()
    {
        SettingsLoadResult result = SettingsTestKit.LoadOptional("\"w\": {\"a\": true, \"b\": true}");

        Assert.False(result.IsError, SettingsTestKit.Paths(result));
    }

    [Fact]
    public void ANestedOptionalObjectGivenAsAnEmptyObject_IsPresent_AndEachMissingLeafIsAnError()
    {
        SettingsSection section = SettingsTestKit.BoolSection(["w.a", "w.n.k", "w.n.m.x", "w.n.m.y"], ["w"], ["w.n.m"]);

        SettingsLoadResult result = SettingsLoader.Load(
            new FakeSettingsRepository(SettingsTestKit.Docs("\"w\": {\"a\": true, \"n\": {\"k\": true, \"m\": {}}}")), section);

        Assert.Equal("docs.w.n.m.x,docs.w.n.m.y", SettingsTestKit.Paths(result));
    }

    // #771: an optional member of one whole object leaves the other whole object all-or-nothing.
    [Fact]
    public void AnOptionalMemberUnderOneWholeObject_LeavesTheOtherWholeObjectAllOrNothing()
    {
        SettingsSection section = SettingsTestKit.BoolSection(["u.a", "u.opt", "v.a", "v.b"], ["u", "v"], ["u.opt"]);

        SettingsLoadResult result = SettingsLoader.Load(
            new FakeSettingsRepository(SettingsTestKit.Docs("\"u\": {\"a\": true}, \"v\": {\"a\": true}")), section);

        SettingsTestKit.AssertSingleError(result, "docs.v", "The object 'v' must give 'b' when it is present");
    }

    // #771: an optional leaf inside a whole object that itself sits in a whole object.
    [Fact]
    public void AnOptionalLeafInsideANestedWholeObject_MayBeAbsent()
    {
        SettingsSection section = SettingsTestKit.BoolSection(["w.n.a", "w.n.opt"], ["w", "w.n"], ["w.n.opt"]);

        SettingsLoadResult result = SettingsLoader.Load(
            new FakeSettingsRepository(SettingsTestKit.Docs("\"w\": {\"n\": {\"a\": true}}")), section);

        Assert.False(result.IsError, SettingsTestKit.Paths(result));
    }

    // #771: a sibling whose name starts with the optional member's name is its own key, not part of the member.
    private static SettingsLoadResult LoadSiblingSection(string members)
    {
        SettingsSection section = SettingsTestKit.BoolSection(["w.a", "w.opt", "w.optX"], ["w"], ["w.opt"]);
        return SettingsLoader.Load(new FakeSettingsRepository(SettingsTestKit.Docs(members)), section);
    }

    [Fact]
    public void ASiblingKeyThatStartsWithTheOptionalMembersName_IsNotTheMember()
    {
        SettingsLoadResult result = LoadSiblingSection("\"w\": {\"a\": true, \"optX\": true}");

        Assert.False(result.IsError, SettingsTestKit.Paths(result));
    }

    [Fact]
    public void TheOptionalMemberGiven_DoesNotStandInForItsSiblingWithTheSamePrefix()
    {
        SettingsLoadResult result = LoadSiblingSection("\"w\": {\"a\": true, \"opt\": true}");

        SettingsTestKit.AssertSingleError(result, "docs.w", "The object 'w' must give 'optX' when it is present");
    }

    [Fact]
    public void SeveralErrors_AreAllReported_EnvelopeFirstThenSectionInDocumentOrder()
    {
        SettingsLoadResult result = SettingsTestKit.Load(
            """
            {
              "zzz": {},
              "schemaVersion": 1,
              "docs": {
                "strict": 1,
                "mode": "x",
                "nope": 1,
                "sessionBudgetBytes": {"claude": 70000},
                "ignore": [1]
              },
              "git": 5
            }
            """);

        Assert.Null(result.Settings);
        Assert.Equal("zzz,git,docs.strict,docs.mode,docs.nope,docs.sessionBudgetBytes.claude,docs.ignore", SettingsTestKit.Paths(result));
    }

    [Fact]
    public void TheGitSectionIsValidatedByAGitLoad()
    {
        SettingsSection git = new("git", [new BoolSetting("flag", "flag", defaultValue: false)]);

        SettingsLoadResult result = SettingsLoader.Load(
            new FakeSettingsRepository("""{"schemaVersion": 1, "docs": {"anything": 1}, "git": {"flag": true}}"""),
            git);

        Assert.True(result.Settings!.GetBool("flag"));
    }

    [Theory]
    [InlineData("true", "True")]
    [InlineData("false", "False")]
    public void AnAutoBool_SetByTheFile_IsADeviationFromAuto(string value, string expected)
    {
        GateSettings settings = SettingsTestKit.Ok(SettingsTestKit.Docs("\"autoFlag\": " + value));

        Assert.Equal(expected, SettingsTestKit.Describe(settings, "bool", "autoFlag"));
        Assert.Equal(["docs.autoFlag|auto|" + value], settings.Deviations.Select(d => d.Key + "|" + d.Default + "|" + d.Value), StringComparer.Ordinal);
    }

    [Fact]
    public void Deviations_FollowDeclarationOrderAndRenderTheirValues()
    {
        GateSettings settings = SettingsTestKit.Ok(
            SettingsTestKit.Docs(
                """
                "pairs": [["kb", "x"], ["x", "kb"]],
                "ignore": ["a", "b"],
                "mode": "block",
                "strict": true,
                "sessionBudgetBytes": {"opencode": 30000, "claude": 49152},
                "knowledgeRoot": "kb"
                """));

        Assert.Equal(
            [
                "docs.sessionBudgetBytes.claude|32768|49152|65536|session budget (claude) 32768 → 49152 bytes",
                "docs.sessionBudgetBytes.opencode|20000|30000|40000|session budget (opencode) 20000 → 30000 bytes",
                "docs.strict|false|true||strict false → true",
                "docs.mode|warn|block||mode warn → block",
                "docs.knowledgeRoot|auto|kb||knowledge root auto → kb",
                "docs.ignore|[]|[a, b]||ignore [] → [a, b]",
                "docs.pairs|[]|[kb ↔ x, x ↔ kb]||pairs [] → [kb ↔ x, x ↔ kb]",
            ],
            settings.Deviations.Select(d => string.Join("|", d.Key, d.Default, d.Value, d.Ceiling, d.HeaderLine)),
            StringComparer.Ordinal);
    }

    [Fact]
    public void AValueEqualToItsDefault_IsNotADeviation()
    {
        GateSettings settings = SettingsTestKit.Ok(
            SettingsTestKit.Docs("\"sessionBudgetBytes\": {\"claude\": 32768}, \"strict\": false, \"mode\": \"warn\", \"ignore\": []"));

        Assert.Empty(settings.Deviations);
    }

    [Fact]
    public void AValueBelowACeilingEqualToTheDefault_IsADeviation()
    {
        GateSettings settings = SettingsTestKit.Ok(SettingsTestKit.Docs("\"skillMdLines\": 300"));

        Assert.Equal("docs.skillMdLines", Assert.Single(settings.Deviations).Key);
    }

    [Fact]
    public void TheHeaderLine_FollowsSpecScenarioS3()
    {
        GateSettings settings = SettingsTestKit.Ok(SettingsTestKit.Docs("\"sessionBudgetBytes\": {\"claude\": 49152}"));

        Assert.Equal("session budget (claude) 32768 → 49152 bytes", Assert.Single(settings.Deviations).HeaderLine);
    }
}
