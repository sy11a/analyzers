using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.CodeAnalysis.Text;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Sy11a.Analyzers.Architecture.Manifest;

public static class ManifestParser
{
    public const string CorePackagedSet = "dotnet-core";
    public const string HostPackagedSet = "dotnet-host";

    private const string PackagedSetResourcePrefix = "Sets/";
    private const int MaxNestingDepth = 64;

    private static readonly Lazy<Dictionary<string, ManifestSet>> _packagedSets =
        new(() => LoadPackagedSets(), LazyThreadSafetyMode.ExecutionAndPublication);

    public static ManifestParseResult Parse(string path, SourceText text)
    {
        if (path is null)
        {
            throw new ArgumentNullException(nameof(path));
        }

        if (text is null)
        {
            throw new ArgumentNullException(nameof(text));
        }

        List<ManifestProblem>? preScan = PreScan(text.ToString());
        if (preScan is not null)
        {
            return ManifestParseResult.FromProblems([.. preScan]);
        }

        YamlStream stream = [];
        try
        {
            using StringReader reader = new(text.ToString());
            stream.Load(reader);
        }
        catch (YamlException exception)
        {
            return ManifestParseResult.FromProblems(
                [new ManifestProblem(
                    "the manifest is not valid YAML: " + exception.Message,
                    Span(exception.Start, exception.End)),
                ]);
        }

        if (stream.Documents.Count is 0)
        {
            return ManifestParseResult.FromProblems([new ManifestProblem("the manifest is empty", EmptySpan())]);
        }

        YamlNode rootNode = stream.Documents[0].RootNode;
        if (rootNode is not YamlMappingNode root)
        {
            return ManifestParseResult.FromProblems([new ManifestProblem("the manifest root must be a mapping", Span(rootNode))]);
        }

        ManifestReader reader2 = new(path);
        try
        {
            reader2.ReadRoot(root);
        }
        catch (YamlException exception)
        {
            return ManifestParseResult.FromProblems(
                [new ManifestProblem(
                    "the manifest is not valid YAML: " + exception.Message,
                    Span(exception.Start, exception.End)),
                ]);
        }

        return reader2.Problems.Count is 0
            ? ManifestParseResult.FromManifest(reader2.Build())
            : ManifestParseResult.FromProblems([.. reader2.Problems]);
    }

    // Walks the event stream without building the document tree: YamlStream.Load recurses over
    // nested collections, so a deeply nested manifest overflows the stack inside an uncatchable
    // path; here depth is tracked iteratively and the manifest is never loaded when it is too deep.
    private static List<ManifestProblem>? PreScan(string text)
    {
        List<ManifestProblem> problems = [];
        int depth = 0;
        int documents = 0;
        LinePositionSpan? secondDocumentStart = null;
        try
        {
            using StringReader reader = new(text);
            IParser parser = new Parser(reader);
            while (parser.MoveNext())
            {
                if (parser.Current is not { } current)
                {
                    continue;
                }

                if (PreScanEvent(current, problems, ref depth, ref documents, ref secondDocumentStart))
                {
                    return problems;
                }
            }
        }
        catch (YamlException exception)
        {
            problems.Add(new ManifestProblem(
                "the manifest is not valid YAML: " + exception.Message,
                Span(exception.Start, exception.End)));
            return problems;
        }

        if (documents > 1)
        {
            problems.Add(new ManifestProblem("the manifest must be a single YAML document", secondDocumentStart!.Value));
        }

        return problems.Count is 0 ? null : problems;
    }

    private static bool PreScanEvent(ParsingEvent current, List<ManifestProblem> problems, ref int depth, ref int documents, ref LinePositionSpan? secondDocumentStart)
    {
        if (current is AnchorAlias or NodeEvent { Anchor.IsEmpty: false })
        {
            problems.Add(new ManifestProblem("anchors and aliases are not supported in the manifest", Span(current.Start, current.End)));
            return true;
        }

        switch (current)
        {
            case SequenceStart or MappingStart:
                {
                    depth++;
                    if (depth > MaxNestingDepth)
                    {
                        problems.Add(new ManifestProblem("the manifest is nested deeper than 64 levels", Span(current.Start, current.End)));
                        return true;
                    }

                    break;
                }

            case SequenceEnd or MappingEnd:
                {
                    depth--;
                    break;
                }

            case DocumentStart:
                {
                    documents++;
                    if (documents is 2)
                    {
                        secondDocumentStart = Span(current.Start, current.Start);
                    }

                    break;
                }
        }

        return false;
    }

    public static bool TryGetPackagedSet(string name, out ManifestSet? set)
    {
        if (_packagedSets.Value.TryGetValue(name, out ManifestSet? found))
        {
            set = found;
            return true;
        }

        set = null;
        return false;
    }

    private static Dictionary<string, ManifestSet> LoadPackagedSets()
    {
        Dictionary<string, ManifestSet> sets = [with(StringComparer.Ordinal)];
        AddPackagedSet(sets, CorePackagedSet);
        AddPackagedSet(sets, HostPackagedSet);
        return sets;
    }

    private static void AddPackagedSet(Dictionary<string, ManifestSet> sets, string name)
    {
        using Stream resource = typeof(ManifestParser).Assembly.GetManifestResourceStream(PackagedSetResourcePrefix + name + ".yaml")
            ?? throw new InvalidOperationException($"the packaged set resource '{PackagedSetResourcePrefix}{name}.yaml' is missing");

        YamlStream yaml = [];
        using StreamReader streamReader = new(resource);
        yaml.Load(streamReader);

        if (yaml.Documents.Count is 0 || yaml.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new InvalidOperationException($"the packaged set '{name}' must be a mapping");
        }

        List<ManifestAllowEntry> allow = [];
        List<string> deny = [];
        foreach (KeyValuePair<YamlNode, YamlNode> pair in root.Children)
        {
            if (ManifestReader.Key(pair.Key) is not { } key || key is not ("allow" or "deny"))
            {
                throw new InvalidOperationException($"the packaged set '{name}' must only have the keys 'allow' and 'deny'");
            }

            if (pair.Value is not YamlSequenceNode sequence)
            {
                throw new InvalidOperationException($"the packaged set '{name}' key '{key}' must be a list");
            }

            foreach (YamlNode item in sequence.Children)
            {
                if (ManifestReader.Scalar(item) is not { } id)
                {
                    throw new InvalidOperationException($"the packaged set '{name}' entries must be strings");
                }

                if (key is "allow")
                {
                    if (!ManifestReader.IsValidAllowId(id))
                    {
                        throw new InvalidOperationException($"the packaged set '{name}' has an invalid ID '{id}'");
                    }

                    allow.Add(ManifestReader.AllowEntry(id));
                }
                else
                {
                    if (!ManifestReader.IsValidDenyId(id))
                    {
                        throw new InvalidOperationException($"the packaged set '{name}' has an invalid ID '{id}'");
                    }

                    deny.Add(id);
                }
            }
        }

        sets.Add(name, new ManifestSet(name, [.. allow], [.. deny]));
    }

    private static LinePositionSpan Span(YamlNode node) => Span(node.Start, node.End);

    private static LinePositionSpan Span(Mark start, Mark end) => new(new LinePosition((int)Math.Max(start.Line, 1) - 1, (int)Math.Max(start.Column, 1) - 1), new LinePosition((int)Math.Max(end.Line, 1) - 1, (int)Math.Max(end.Column, 1) - 1));

    private static LinePositionSpan EmptySpan() => new(new LinePosition(0, 0), new LinePosition(0, 0));
}
