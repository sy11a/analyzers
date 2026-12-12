namespace Sy11a.Architecture.Tests;

// The ". Fix: ..." tail each own architecture diagnostic ends with, copied
// from the production message formats so an assertion on a whole message
// stays exact (decisions W2, W3).
internal static class FixClauses
{
    public const string Sya0001 = ". Fix: move the code so the use goes through a namespace the rules allow, or invert it through an interface; change architecture.yaml only when the dependency is intended.";

    public const string Sya0002 = ". Fix: take the capability from outside the layer (a constructor parameter or an interface the layer owns) instead of calling the denied API.";

    public const string Sya0003 = ". Fix: break the cycle by moving the shared type into a lower namespace both may use, or by inverting one edge through an interface owned by the lower side.";

    public const string Sya0004 = ". Fix: remove the debt edge from architecture.yaml.";

    public const string Sya0101 = ". Fix: split the method into smaller ones that each make one decision, or replace branch chains with a lookup or polymorphism.";

    public const string Sya0102 = ". Fix: extract cohesive parts into named methods or types until each piece is short and does one thing.";

    public const string Sya0103 = ". Fix: split the type by responsibility so that each part depends on few types, or put a facade or an interface in front of a cluster it only passes through.";

    public const string Sya0104 = ". Fix: flatten the hierarchy by composing the behaviours as fields or interfaces instead of inheriting them.";

    public const string Sya0105 = ". Fix: bring the symbol back to its recorded value or lower.";

    public const string Sya0106 = ". Fix: when the value is now within the limit, or the symbol or metric is gone, remove the entry; when it is only lower, set the entry to the current value.";

    public const string Sya0205 = ". Fix: remove the entry from architecture.yaml.";

    public const string Sya0901 = ". Fix: correct architecture.yaml so it parses and every name in it is defined, keep exactly one architecture.yaml above the project, or create it with `sy11a-arch init`.";
}
