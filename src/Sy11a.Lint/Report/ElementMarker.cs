namespace Sy11a.Lint.Report;

internal readonly record struct ElementMarker(string Name, bool IsClose, bool IsSelfClosing, int Column);
