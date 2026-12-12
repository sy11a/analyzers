namespace Sy11a.Test.Tests;

public sealed class TestMethodIndexTests
{
    private static TestMethodIndex Parse(string source) => TestMethodIndex.Parse(source, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("[Fact]")]
    [InlineData("[Theory]")]
    [InlineData("[Xunit.Fact]")]
    [InlineData("[FactAttribute]")]
    [InlineData("[global::Xunit.Theory]")]
    [InlineData("[Fact(Skip = \"x\")]")]
    public void Parse_FindsTheTestAttributeForms(string attribute)
    {
        TestMethodIndex index = Parse($$"""
            class C
            {
                {{attribute}}
                public void M() { }
            }
            """);

        Assert.Equal("C.M", Assert.Single(index.Methods).Key);
    }

    [Theory]
    [InlineData("[Fact(Skip = \"x\")]", true)]
    [InlineData("[Theory(SkipWhen = \"y\")]", true)]
    [InlineData("[Fact(SkipUnless = \"z\")]", true)]
    [InlineData("[Fact]", false)]
    [InlineData("[Fact(DisplayName = \"d\")]", false)]
    public void Parse_SetsSkippedFromTheNamedArguments(string attribute, bool skipped)
    {
        TestMethodIndex index = Parse($$"""
            class C
            {
                {{attribute}}
                public void M() { }
            }
            """);

        Assert.Equal(skipped, Assert.Single(index.Methods).Value.Skipped);
    }

    [Fact]
    public void Parse_IgnoresMethodsWithoutATestAttribute()
    {
        TestMethodIndex index = Parse("""
            class C
            {
                public void Plain() { }

                [InlineData(1)]
                public void DataOnly(int x) { }

                [Factory]
                public void Other() { }
            }
            """);

        Assert.Empty(index.Methods);
    }

    [Fact]
    public void Parse_KeyWithFileScopedNamespace()
    {
        TestMethodIndex index = Parse("""
            namespace My.Tests;

            class C
            {
                [Fact]
                public void M() { }
            }
            """);

        Assert.Equal("My.Tests.C.M", Assert.Single(index.Methods).Key);
    }

    [Fact]
    public void Parse_KeyWithBlockNamespace()
    {
        TestMethodIndex index = Parse("""
            namespace My.Tests
            {
                class C
                {
                    [Fact]
                    public void M() { }
                }
            }
            """);

        Assert.Equal("My.Tests.C.M", Assert.Single(index.Methods).Key);
    }

    [Fact]
    public void Parse_KeyWithNestedNamespaces()
    {
        TestMethodIndex index = Parse("""
            namespace Outer
            {
                namespace Inner
                {
                    class C
                    {
                        [Fact]
                        public void M() { }
                    }
                }
            }
            """);

        Assert.Equal("Outer.Inner.C.M", Assert.Single(index.Methods).Key);
    }

    [Fact]
    public void Parse_KeyWithNestedClassJoinsWithPlus()
    {
        TestMethodIndex index = Parse("""
            namespace N;

            class Outer
            {
                class Inner
                {
                    [Fact]
                    public void M() { }
                }
            }
            """);

        Assert.Equal("N.Outer+Inner.M", Assert.Single(index.Methods).Key);
    }

    [Fact]
    public void Parse_KeyWithGenericClassDropsTypeParameters()
    {
        TestMethodIndex index = Parse("""
            namespace N;

            class Box<T>
            {
                [Fact]
                public void M() { }
            }
            """);

        Assert.Equal("N.Box.M", Assert.Single(index.Methods).Key);
    }

    [Fact]
    public void Parse_KeyWithNoNamespace()
    {
        TestMethodIndex index = Parse("""
            class C
            {
                [Fact]
                public void M() { }
            }
            """);

        Assert.Equal("C.M", Assert.Single(index.Methods).Key);
    }

    [Fact]
    public void Parse_SpanStartsAtTheFirstAttributeLineAndEndsAtTheClosingBrace()
    {
        TestMethodIndex index = Parse("""
            class C
            {
                [Trait("a", "b")]
                [Fact]
                public void M()
                {
                    int x = 1;
                }
            }
            """);

        TestMethodDeclaration declaration = index.Methods["C.M"];

        Assert.Equal(3, declaration.StartLine);
        Assert.Equal(8, declaration.EndLine);
    }

    private static string HashOf(string method)
    {
        return Parse($$"""
            class C
            {
            {{method}}
            }
            """).Methods.Values.Single().BodyHash;
    }

    [Fact]
    public void BodyHash_IsStableUnderFormattingAndComments()
    {
        string compact = HashOf("[Fact] public void M() { int x = 1; Assert.Equal(1, x); }");
        string spread = HashOf("""
            [Fact]
            // a comment
            public void M()
            {
                int x   =   1; /* inline */
                Assert.Equal(1,
                    x);
            }
            """);

        Assert.Equal(compact, spread);
    }

    [Fact]
    public void BodyHash_IsStableUnderARename()
    {
        Assert.Equal(
            HashOf("[Fact] public void Before() { int x = 1; }"),
            HashOf("[Fact] public void After() { int x = 1; }"));
    }

    [Fact]
    public void BodyHash_IsStableWhenAPinsTraitIsAdded()
    {
        string plain = HashOf("[Fact] public void M() { int x = 1; }");

        Assert.Equal(plain, HashOf("[Fact] [Trait(\"Pins\", \"keeps the old behaviour\")] public void M() { int x = 1; }"));
        Assert.Equal(plain, HashOf("[Fact, Trait(\"Pins\", \"keeps the old behaviour\")] public void M() { int x = 1; }"));
        Assert.Equal(plain, HashOf("[Fact] [Trait(\"Pins\", \"short\")] public void M() { int x = 1; }"));
    }

    [Fact]
    public void BodyHash_ChangesWithABodyEdit()
    {
        Assert.NotEqual(
            HashOf("[Fact] public void M() { int x = 1; }"),
            HashOf("[Fact] public void M() { int x = 2; }"),
            StringComparer.Ordinal);
    }

    [Fact]
    public void BodyHash_ChangesWithAnotherTrait()
    {
        Assert.NotEqual(
            HashOf("[Fact] public void M() { int x = 1; }"),
            HashOf("[Fact] [Trait(\"Category\", \"slow and long\")] public void M() { int x = 1; }"),
            StringComparer.Ordinal);
    }

    [Fact]
    public void BodyHash_ChangesWithTheAttributeAndSignature()
    {
        string fact = HashOf("[Fact] public void M() { }");

        Assert.NotEqual(fact, HashOf("[Fact(Skip = \"x\")] public void M() { }"), StringComparer.Ordinal);
        Assert.NotEqual(fact, HashOf("[Fact] public async Task M() { }"), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("Trait(\"Pins\", \"the narrowing fix keeps it\")", "the narrowing fix keeps it")]
    [InlineData("Xunit.Trait(\"Pins\", \"  padded reason here  \")", "padded reason here")]
    [InlineData("TraitAttribute(\"Pins\", \"exactly 12 ch\")", "exactly 12 ch")]
    [InlineData("Trait(\"Pins\", \"eleven char\")", null)]
    [InlineData("Trait(\"Pins\", \"\")", null)]
    [InlineData("Trait(\"Pins\", \"            \")", null)]
    [InlineData("Trait(\"Pins\")", null)]
    [InlineData("Trait(\"Other\", \"a long enough reason\")", null)]
    [InlineData("Trait(Name, \"a long enough reason\")", null)]
    public void Parse_ReadsThePinsReason(string trait, string? reason)
    {
        TestMethodIndex index = Parse($$"""
            class C
            {
                [Fact]
                [{{trait}}]
                public void M() { }
            }
            """);

        Assert.Equal(reason, index.Methods["C.M"].PinsReason);
    }

    [Fact]
    public void Parse_PinsReasonIsNullWithoutATrait()
    {
        TestMethodIndex index = Parse("class C { [Fact] public void M() { } }");

        Assert.Null(index.Methods["C.M"].PinsReason);
    }

    [Fact]
    public void Parse_CountsInlineDataAndSetsIsTheory()
    {
        TestMethodIndex index = Parse("""
            class C
            {
                [Theory]
                [InlineData(1)]
                [Xunit.InlineData(2)]
                [InlineDataAttribute(3)]
                [MemberData("Other")]
                public void T(int x) { }

                [Theory]
                [MemberData("Other")]
                public void NoInline(int x) { }

                [Fact]
                public void F() { }
            }
            """);

        Assert.True(index.Methods["C.T"].IsTheory);
        Assert.Equal(3, index.Methods["C.T"].InlineDataCount);
        Assert.True(index.Methods["C.NoInline"].IsTheory);
        Assert.Equal(0, index.Methods["C.NoInline"].InlineDataCount);
        Assert.False(index.Methods["C.F"].IsTheory);
        Assert.Equal(0, index.Methods["C.F"].InlineDataCount);
    }

    [Fact]
    public void Parse_OnlyInlineData_IsTrueOnlyWhenInlineDataIsTheWholeDataSource()
    {
        TestMethodIndex index = Parse("""
            class C
            {
                [Theory]
                [InlineData(1)]
                [InlineData(2)]
                public void Only(int x) { }

                [Theory]
                [InlineData(1)]
                [MemberData("Other")]
                public void WithMember(int x) { }

                [Theory]
                [InlineData(1)]
                [ClassData(typeof(object))]
                public void WithClass(int x) { }

                [Theory]
                [MemberData("Other")]
                public void NoInline(int x) { }

                [Fact]
                public void F() { }
            }
            """);

        Assert.True(index.Methods["C.Only"].OnlyInlineData);
        Assert.False(index.Methods["C.WithMember"].OnlyInlineData);
        Assert.False(index.Methods["C.WithClass"].OnlyInlineData);
        Assert.False(index.Methods["C.NoInline"].OnlyInlineData);
        Assert.False(index.Methods["C.F"].OnlyInlineData);
    }
}
