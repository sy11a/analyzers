namespace Sy11aTemplateNamespace;

/// <summary>
/// Marker interface for aggregate roots. The sy11a shape rules SYA0203 (an aggregate must
/// not have a non-private <c>set</c> or <c>init</c> accessor on its properties, and no
/// non-private non-readonly instance field) and SYA0204 (an aggregate exposes mutable
/// collections as <c>IReadOnlyList&lt;T&gt;</c>, <c>IReadOnlyCollection&lt;T&gt;</c> or
/// <c>IReadOnlyDictionary&lt;K,V&gt;</c> over a private field) apply to a type whose own
/// base list names this interface by simple name.
/// </summary>
internal interface IAggregateRoot;
