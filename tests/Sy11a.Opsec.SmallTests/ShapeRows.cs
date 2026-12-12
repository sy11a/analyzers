using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// What the shape rows share: the two shape rules over the shipped file, a scanned file of a row, and the findings of a check
/// spelled <c>line:column:shape-id</c> after the finding's shape every row holds to (R-024) is asserted - the rule's id, the
/// <c>&lt;kind&gt; shape (&lt;id&gt;)</c> message, the shown path, and a region of no length.
/// </summary>
internal static class ShapeRows
{
    public static SecretShapeRule Secrets { get; } = new(OpsecRules.Embedded.Of(OpsecRules.SecretRuleId));

    public static EngagementDataRule Engagement { get; } = new(OpsecRules.Embedded.Of(OpsecRules.EngagementRuleId));

    public static ScannedFile Text(string content, string path = "a.txt") => new(path, path, content, Bytes: null);

    public static ScannedFile Binary(string content, string path = "blob.bin")
        => new(path, path, Text: null, [0x00, .. Encoding.UTF8.GetBytes(content), 0x00]);

    /// <summary>
    /// The findings of <paramref name="rule"/> on <paramref name="file"/>, spelled <c>line:column:id</c> and space-joined.
    /// </summary>
    public static string Spelled(IOpsecRule rule, ScannedFile file)
    {
        List<Finding> findings = [];
        rule.Check(file, findings);

        Dictionary<string, OpsecShape> shapes = OpsecRules.Embedded.Shapes.ToDictionary(static shape => shape.Id, StringComparer.Ordinal);
        return string.Join(' ', findings.Select(finding =>
        {
            Assert.Equal(rule.Info.Id, finding.RuleId);
            Assert.Equal("error", finding.Level);
            Assert.Equal(file.ShownPath, finding.Path);
            Assert.Equal((finding.StartLine, finding.StartColumn), (finding.EndLine, finding.EndColumn));
            Assert.Empty(finding.Projects);
            Assert.Empty(finding.TargetFrameworks);
            Assert.EndsWith(")", finding.Message, StringComparison.Ordinal);
            string id = finding.Message[(finding.Message.LastIndexOf('(', StringComparison.Ordinal) + 1)..^1];
            Assert.Equal(shapes[id].Kind + " shape (" + id + ")", finding.Message);
            return string.Create(CultureInfo.InvariantCulture, $"{finding.StartLine}:{finding.StartColumn}:{id}");
        }));
    }

    /// <summary>
    /// The one line <c>"x " + value + " y"</c>: the value at column 3, or the empty spelling when the rule finds nothing.
    /// </summary>
    public static string OnALine(IOpsecRule rule, string value) => Spelled(rule, Text("x " + value + " y"));
}
