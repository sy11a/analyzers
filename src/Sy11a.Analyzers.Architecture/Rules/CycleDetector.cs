using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Sy11a.Analyzers.Architecture.Rules;

// SYA0003 (0003 "Cycles"): Tarjan over the namespace edges recorded while walking
// uses. Only edges whose endpoints both contain source types of this compilation
// take part; every strongly connected component of more than one namespace is one
// cycle, listed from its ordinal-smallest namespace following edges in ordinal
// order, and located at the first use of the edge leaving that namespace.
public static class CycleDetector
{
    public static ImmutableArray<(ImmutableArray<string> Namespaces, Location Location)> Find(
        ImmutableArray<EdgeUse> edges,
        ImmutableArray<string> sourceNamespaces)
    {
        HashSet<string> sources = [with(StringComparer.Ordinal)];
        foreach (string source in sourceNamespaces)
        {
            _ = sources.Add(source ?? string.Empty);
        }

        Graph graph = BuildGraph(edges, sources);
        List<ImmutableArray<string>> components = StronglyConnectedComponents(graph);
        ImmutableArray<(ImmutableArray<string> Namespaces, Location Location)>.Builder result =
            ImmutableArray.CreateBuilder<(ImmutableArray<string>, Location)>(components.Count);
        foreach (ImmutableArray<string> component in components)
        {
            result.Add(CycleOf(graph, component));
        }

        return result.MoveToImmutable();
    }

    private static Graph BuildGraph(ImmutableArray<EdgeUse> edges, HashSet<string> sources)
    {
        Graph graph = new();
        foreach (EdgeUse edge in edges)
        {
            if (!sources.Contains(edge.From) || !sources.Contains(edge.To))
            {
                continue;
            }

            if (!graph.Adjacency.TryGetValue(edge.From, out List<string>? targets))
            {
                targets = [];
                graph.Adjacency[edge.From] = targets;
            }

            if (!targets.Contains(edge.To))
            {
                targets.Add(edge.To);
            }

            graph.FirstUses[(edge.From, edge.To)] = edge.Location;
        }

        foreach (List<string> targets in graph.Adjacency.Values)
        {
            targets.Sort(StringComparer.Ordinal);
        }

        return graph;
    }

    private static List<ImmutableArray<string>> StronglyConnectedComponents(Graph graph)
    {
        HashSet<string> nodeSet = new(graph.Adjacency.Keys, StringComparer.Ordinal);
        foreach (List<string> targets in graph.Adjacency.Values)
        {
            nodeSet.UnionWith(targets);
        }

        List<string> nodes = [.. nodeSet];
        nodes.Sort(StringComparer.Ordinal);
        Tarjan state = new(graph.Adjacency, nodes.Count);
        foreach (string node in nodes)
        {
            if (!state.Index.ContainsKey(node))
            {
                state.Visit(node);
            }
        }

        return state.Components;
    }

    private static (ImmutableArray<string> Namespaces, Location Location) CycleOf(Graph graph, ImmutableArray<string> component)
    {
        string start = component[0];
        CycleSearch search = new(graph, component, start);
        if (!search.Run())
        {
            throw new InvalidOperationException($"A strongly connected component of more than one namespace always contains a cycle, but none was found from '{start}'.");
        }

        ImmutableArray<string> path = search.Path;
        return (path, graph.FirstUses[(path[0], path[1])]);
    }

    private sealed class Graph
    {
        public Graph()
        {
            Adjacency = [with(global::System.StringComparer.Ordinal)];
            FirstUses = [];
        }

        public Dictionary<string, List<string>> Adjacency { get; }

        public Dictionary<(string From, string To), Location> FirstUses { get; }
    }

    private sealed class Tarjan
    {
        private enum StepResult
        {
            Advance,
            Done,
        }

        private readonly Dictionary<string, List<string>> _adjacency;
        private readonly int _totalNodes;
        private readonly List<string> _stack = [];
        private readonly HashSet<string> _onStack = [with(StringComparer.Ordinal)];

        public Tarjan(Dictionary<string, List<string>> adjacency, int totalNodes)
        {
            _adjacency = adjacency;
            _totalNodes = totalNodes;
            Index = [with(global::System.StringComparer.Ordinal)];
            LowLink = [with(global::System.StringComparer.Ordinal)];
            Components = [];
        }

        public Dictionary<string, int> Index { get; }

        public Dictionary<string, int> LowLink { get; }

        public List<ImmutableArray<string>> Components { get; }

        public void Visit(string node)
        {
            int index = Index.Count;
            Index[node] = index;
            LowLink[node] = index;
            _stack.Add(node);
            _ = _onStack.Add(node);
            _ = _adjacency.TryGetValue(node, out List<string>? targets);
            List<Frame> frames = [new(node, targets, 0, index)];

            while (frames.Count > 0)
            {
                StepResult result = Step(frames);
                if (result is StepResult.Done)
                {
                    FinalizeTop(frames);
                }
            }
        }

        private StepResult Step(List<Frame> frames)
        {
            Frame top = frames[frames.Count - 1];
            List<string>? topTargets = top.Targets;
            if (topTargets is null)
            {
                return StepResult.Done;
            }

            while (top.Position < topTargets.Count)
            {
                string target = topTargets[top.Position];
                top.Position++;
                if (!Index.TryGetValue(target, out int targetIndex))
                {
                    int childIndex = Index.Count;
                    Index[target] = childIndex;
                    LowLink[target] = childIndex;
                    _stack.Add(target);
                    _ = _onStack.Add(target);
                    if (frames.Count >= _totalNodes)
                    {
                        throw new InvalidOperationException("Tarjan's iterative frame stack would exceed the number of nodes in the graph.");
                    }

                    _ = _adjacency.TryGetValue(target, out List<string>? childTargets);
                    frames.Add(new Frame(target, childTargets, 0, childIndex));
                    return StepResult.Advance;
                }

                if (_onStack.Contains(target))
                {
                    LowLink[top.Node] = Math.Min(LowLink[top.Node], targetIndex);
                }
            }

            return StepResult.Done;
        }

        private void FinalizeTop(List<Frame> frames)
        {
            Frame top = frames[frames.Count - 1];
            frames.RemoveAt(frames.Count - 1);
            if (LowLink[top.Node] == top.Index)
            {
                CollectComponent(top.Node);
            }

            PropagateLowLink(frames, top);
        }

        private void PropagateLowLink(List<Frame> frames, Frame child)
        {
            if (frames.Count is 0)
            {
                return;
            }

            LowLink[frames[frames.Count - 1].Node] = Math.Min(LowLink[frames[frames.Count - 1].Node], LowLink[child.Node]);
        }

        private void CollectComponent(string node)
        {
            ImmutableArray<string>.Builder component = ImmutableArray.CreateBuilder<string>();
            string member;
            do
            {
                member = _stack[_stack.Count - 1];
                _stack.RemoveAt(_stack.Count - 1);
                _ = _onStack.Remove(member);
                component.Add(member);
            }
            while (!string.Equals(member, node, StringComparison.Ordinal));

            if (component.Count is <= 1)
            {
                return;
            }

            component.Sort(StringComparer.Ordinal);
            Components.Add(component.ToImmutable());
        }

        private sealed class Frame
        {
            public Frame(string node, List<string>? targets, int position, int index)
            {
                Node = node;
                Targets = targets;
                Position = position;
                Index = index;
            }

            public string Node { get; }

            public List<string>? Targets { get; }

            public int Position { get; set; }

            public int Index { get; }
        }
    }

    private sealed class CycleSearch
    {
        private readonly Graph _graph;
        private readonly ImmutableArray<string> _component;
        private readonly HashSet<string> _componentSet;
        private readonly string _start;
        private readonly List<string> _path;
        private readonly HashSet<string> _visited;
        private readonly List<Frame> _frames;

        public CycleSearch(Graph graph, ImmutableArray<string> component, string start)
        {
            _graph = graph;
            _component = component;
            _componentSet = new HashSet<string>(component, StringComparer.Ordinal);
            _start = start;
            _path = [start];
            _visited = [with(StringComparer.Ordinal), start];
            _ = graph.Adjacency.TryGetValue(start, out List<string>? startTargets);
            _frames = [new(startTargets, 0)];
        }

        public ImmutableArray<string> Path => [.. _path];

        public bool Run()
        {
            while (_frames.Count > 0)
            {
                StepResult step = Step();
                if (step is StepResult.Found)
                {
                    return true;
                }

                if (step is StepResult.Done)
                {
                    _frames.RemoveAt(_frames.Count - 1);
                    if (_frames.Count > 0)
                    {
                        _path.RemoveAt(_path.Count - 1);
                    }
                }
            }

            return false;
        }

        private enum StepResult
        {
            Advance,
            Found,
            Done,
        }

        private StepResult Step()
        {
            Frame top = _frames[_frames.Count - 1];
            List<string>? topTargets = top.Targets;
            if (topTargets is null)
            {
                return StepResult.Done;
            }

            while (top.Position < topTargets.Count)
            {
                string target = topTargets[top.Position];
                top.Position++;
                if (string.Equals(target, _start, StringComparison.Ordinal))
                {
                    return StepResult.Found;
                }

                if (_componentSet.Contains(target) && _visited.Add(target))
                {
                    if (_path.Count >= _component.Length)
                    {
                        throw new InvalidOperationException("CycleOf's path would exceed the length of the component.");
                    }

                    _path.Add(target);
                    _ = _graph.Adjacency.TryGetValue(target, out List<string>? childTargets);
                    _frames.Add(new Frame(childTargets, 0));
                    return StepResult.Advance;
                }
            }

            return StepResult.Done;
        }

        private sealed class Frame
        {
            public Frame(List<string>? targets, int position)
            {
                Targets = targets;
                Position = position;
            }

            public List<string>? Targets { get; }

            public int Position { get; set; }
        }
    }
}
