using System;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class NamespacePattern
{
    public const string GlobalPattern = "<global>";

    private readonly string[] _segments;
    private readonly bool _subtree;

    private NamespacePattern(string pattern, string[] segments, bool subtree, LinePositionSpan span, bool isGlobal)
    {
        Pattern = pattern;
        _segments = segments;
        _subtree = subtree;
        Span = span;
        IsGlobal = isGlobal;
    }

    public string Pattern { get; }

    public bool IsGlobal { get; }

    public LinePositionSpan Span { get; }

    public static bool TryParse(string? text, out NamespacePattern? pattern) => TryParse(text, allowGlobal: false, span: default, out pattern);

    public static bool TryParse(string? text, bool allowGlobal, out NamespacePattern? pattern) =>
        TryParse(text, allowGlobal, span: default, out pattern);

    public static bool TryParse(string? text, bool allowGlobal, LinePositionSpan span, out NamespacePattern? pattern)
    {
        pattern = null;
        if (text is not { Length: > 0 })
        {
            return false;
        }

        if (text is GlobalPattern)
        {
            if (!allowGlobal)
            {
                return false;
            }

            pattern = new NamespacePattern(pattern: text, segments: [], subtree: false, span: span, isGlobal: true);
            return true;
        }

        string[] segments = text.Split('.');
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (segment.Length is 0)
            {
                return false;
            }

            if (segment is "*")
            {
                continue;
            }

            if (!IsIdentifier(segment))
            {
                return false;
            }
        }

        bool subtree = segments.Length > 1 && segments[segments.Length - 1] is "*";
        pattern = new NamespacePattern(pattern: text, segments: segments, subtree: subtree, span: span, isGlobal: false);
        return true;
    }

    public bool Matches(string ns)
    {
        if (IsGlobal)
        {
            return string.IsNullOrEmpty(ns);
        }

        if (string.IsNullOrEmpty(ns))
        {
            return false;
        }

        string[] parts = ns.Split('.');
        int matchLength = _subtree ? _segments.Length - 1 : _segments.Length;
        if (parts.Length < matchLength)
        {
            return false;
        }

        if (!_subtree && parts.Length != matchLength)
        {
            return false;
        }

        for (int i = 0; i < matchLength; i++)
        {
            if (_segments[i] is not "*" && !string.Equals(_segments[i], parts[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public override string ToString() => Pattern;

    private static bool IsIdentifier(string segment)
    {
        if (segment[0] is not ('_' or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z')))
        {
            return false;
        }

        for (int i = 1; i < segment.Length; i++)
        {
            if (segment[i] is not ('_' or (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z')))
            {
                return false;
            }
        }

        return true;
    }
}
