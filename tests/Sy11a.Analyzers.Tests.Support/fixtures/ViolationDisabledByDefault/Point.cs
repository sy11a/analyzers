using System;

[assembly: CLSCompliant(false)]

namespace ViolationDisabledByDefault;

// MA0175 is disabled by default in Meziantou; the package switches it on.
public record class Point(int X);
