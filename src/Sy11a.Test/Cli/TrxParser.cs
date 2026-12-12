using System.Globalization;
using System.Xml.Linq;

namespace Sy11a.Test.Cli;

// Parses the xunit TRX report into test results. The bytes are the
// caller's — TestRunner hands over what its link-safe read returned
// (#884); the parser never opens a file of the sandbox-writable results
// directory itself. Only a TRX in the VisualStudio
// TeamTest 2010 namespace is parsed; anything else (and any text without direct
// Results/UnitTestResult children) is "no TRX", so the caller falls back to the
// project-level failure with the output tail. InnerResults are not read: they hold
// MTP's inner session data, not the flat test results. A result's MethodKey comes
// from the TestDefinitions/UnitTest whose id equals the result's testId.
internal static class TrxParser
{
    private const string TrxNamespaceName = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    public static IReadOnlyList<TrxTestResult> ParseText(string trxText)
    {
        XDocument document = XDocument.Parse(trxText);
        XElement? root = document.Root;
        XNamespace ns = TrxNamespaceName;
        if (root?.Name.Namespace != ns)
        {
            return [];
        }

        XElement? results = root.Element(ns + "Results");
        if (results is null)
        {
            return [];
        }

        Dictionary<string, string> methodKeys = ParseMethodKeys(root, ns);
        List<TrxTestResult> parsed = [];
        foreach (XElement element in results.Elements(ns + "UnitTestResult"))
        {
            parsed.Add(CreateResult(element, ns, methodKeys));
        }

        return parsed;
    }

    // The id -> "className.name" map of the TRX's TestDefinitions (the
    // TestMethodIndex key form). A UnitTest without an id, a TestMethod, or a
    // non-empty class and method name adds no entry.
    private static Dictionary<string, string> ParseMethodKeys(XElement root, XNamespace ns)
    {
        Dictionary<string, string> methodKeys = [with(StringComparer.Ordinal)];
        XElement? testDefinitions = root.Element(ns + "TestDefinitions");
        if (testDefinitions is null)
        {
            return methodKeys;
        }

        foreach (XElement unitTest in testDefinitions.Elements(ns + "UnitTest"))
        {
            string? id = unitTest.Attribute("id")?.Value;
            XElement? testMethod = unitTest.Element(ns + "TestMethod");
            string? className = testMethod?.Attribute("className")?.Value;
            string? name = testMethod?.Attribute("name")?.Value;
            if (id is not null && testMethod is not null && className is { Length: > 0 } && name is { Length: > 0 })
            {
                methodKeys[id] = className + "." + name;
            }
        }

        return methodKeys;
    }

    private static TrxTestResult CreateResult(XElement element, XNamespace ns, Dictionary<string, string> methodKeys)
    {
        string testName = element.Attribute("testName")?.Value ?? string.Empty;
        string outcome = element.Attribute("outcome")?.Value ?? string.Empty;
        string? message = element.Element(ns + "Output")?.Element(ns + "ErrorInfo")?.Element(ns + "Message")?.Value;
        string? testId = element.Attribute("testId")?.Value;
        string? methodKey = testId is not null && methodKeys.TryGetValue(testId, out string? key) ? key : null;
        TimeSpan? duration = ParseDuration(element.Attribute("duration")?.Value);
        return new TrxTestResult(testName, outcome, message, methodKey) { Duration = duration };
    }

    // The TRX duration attribute is hh:mm:ss.fffffff. Missing or unparsable
    // gives null so the slowest-tests report (R-087) can drop the row.
    internal static TimeSpan? ParseDuration(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out TimeSpan parsed) ? parsed : null;
    }
}
