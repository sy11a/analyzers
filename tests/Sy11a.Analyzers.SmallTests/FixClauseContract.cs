using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// The contract every own diagnostic keeps (decisions W2, W3): its message ends with a ". Fix: ..." clause, it has a
/// description and a help link, and none of those texts points at a way around the rule. The descriptors are found by
/// reflection over every <see cref="DiagnosticAnalyzer"/> of one assembly. Linked into the Sy11a.Arch.SmallTests project.
/// </summary>
internal static class FixClauseContract
{
    private const string FixMarker = ". Fix: ";

    private static readonly string[] _forbiddenWords = ["suppress", "pragma", "NoWarn", "baseline"];

    /// <summary>
    /// The descriptors of the analyzers of <paramref name="assembly"/> whose id starts with <paramref name="idPrefix"/>.
    /// </summary>
    public static List<DiagnosticDescriptor> DescriptorsOf(Assembly assembly, string idPrefix)
    {
        List<DiagnosticDescriptor> found = [];

        foreach (Type type in assembly.GetTypes().Where(t => t.IsPublic && !t.IsAbstract && t.IsSubclassOf(typeof(DiagnosticAnalyzer))))
        {
            DiagnosticAnalyzer analyzer = (DiagnosticAnalyzer)Activator.CreateInstance(type)!;
            foreach (DiagnosticDescriptor descriptor in analyzer.SupportedDiagnostics)
            {
                if (descriptor.Id.StartsWith(idPrefix, StringComparison.Ordinal))
                {
                    found.Add(descriptor);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// One line per broken promise, each naming the descriptor id and what is missing; empty when the contract holds.
    /// </summary>
    public static List<string> Violations(IEnumerable<DiagnosticDescriptor> descriptors)
    {
        List<string> violations = [];

        foreach (DiagnosticDescriptor descriptor in descriptors)
        {
            string format = descriptor.MessageFormat.ToString(CultureInfo.InvariantCulture);
            string description = descriptor.Description.ToString(CultureInfo.InvariantCulture);
            int fixAt = format.IndexOf(FixMarker, StringComparison.Ordinal);

            if (fixAt < 0)
            {
                violations.Add(descriptor.Id + ": the MessageFormat has no \"" + FixMarker + "\" clause: " + format);
            }

            if (description.Length is 0)
            {
                violations.Add(descriptor.Id + ": the Description is empty");
            }

            if (string.IsNullOrEmpty(descriptor.HelpLinkUri))
            {
                violations.Add(descriptor.Id + ": the HelpLinkUri is empty");
            }

            string fix = fixAt < 0 ? string.Empty : format[(fixAt + FixMarker.Length)..];

            foreach (string word in _forbiddenWords)
            {
                AddWhenContained(violations, descriptor.Id, "MessageFormat", format, word);
                AddWhenContained(violations, descriptor.Id, "Description", description, word);
                AddWhenContained(violations, descriptor.Id, "Fix text", fix, word);
            }
        }

        return violations;
    }

    /// <summary>
    /// The whole check for one id prefix of one assembly, with the floors that keep an empty reflection result from passing.
    /// </summary>
    public static void AssertHolds(Assembly assembly, string idPrefix, int minimumDistinctIds, int minimumDescriptors)
    {
        List<DiagnosticDescriptor> descriptors = DescriptorsOf(assembly, idPrefix);
        int distinctIds = descriptors.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count();

        Xunit.Assert.True(
            distinctIds >= minimumDistinctIds,
            string.Create(CultureInfo.InvariantCulture, $"{idPrefix}*: found {distinctIds} distinct ids, expected at least {minimumDistinctIds}"));
        Xunit.Assert.True(
            descriptors.Count >= minimumDescriptors,
            string.Create(CultureInfo.InvariantCulture, $"{idPrefix}*: found {descriptors.Count} descriptors, expected at least {minimumDescriptors}"));

        List<string> violations = Violations(descriptors);
        Xunit.Assert.True(violations.Count is 0, string.Join(Environment.NewLine, violations));
    }

    private static void AddWhenContained(List<string> violations, string id, string field, string text, string word)
    {
        if (!text.Contains(word, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        violations.Add(id + ": the " + field + " contains \"" + word + "\": " + text);
    }
}
