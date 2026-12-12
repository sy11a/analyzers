using System;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Analyzers.Architecture.Rules;

public sealed class DebtEdge
{
    public DebtEdge(ManifestRule rule, RuleTarget target)
    {
        Rule = rule ?? throw new ArgumentNullException(nameof(rule));
        Target = target ?? throw new ArgumentNullException(nameof(target));
    }

    public ManifestRule Rule { get; }

    public RuleTarget Target { get; }
}
