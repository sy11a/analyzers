### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SYA0901 | Architecture | Error | The architecture manifest is missing or invalid
SYA0001 | Architecture | Error | A use that no architecture rule allows
SYA0002 | Architecture | Error | A use of a denied API
SYA0003 | Architecture | Error | A namespace cycle
SYA0004 | Architecture | Error | A debt edge that no longer occurs
SYA0101 | Architecture | Error | Cyclomatic complexity over the threshold
SYA0102 | Architecture | Error | Maintainability index under the threshold
SYA0103 | Architecture | Error | Class coupling over the threshold
SYA0104 | Architecture | Error | Depth of inheritance over the threshold
SYA0105 | Architecture | Error | A metric above its recorded debt
SYA0106 | Architecture | Error | A metric debt entry that is stale or too high
SYA0201 | Architecture | Error | A value object that is not a sealed record or a readonly record struct
SYA0202 | Architecture | Error | A value object with mutable state
SYA0203 | Architecture | Error | An aggregate with a non-private setter or mutable field
SYA0204 | Architecture | Error | An aggregate that exposes a mutable collection
SYA0205 | Architecture | Error | A shape debt entry that is stale
