namespace Sy11aTemplateNamespace;

/// <summary>
/// Marker interface for value objects. The sy11a shape rules SYA0201 (a value object must
/// be a sealed record or a readonly record struct) and SYA0202 (a value object must not have
/// a <c>set</c> accessor or a non-readonly instance field; <c>init</c> is allowed) apply to a
/// type whose own base list names this interface by simple name.
/// </summary>
internal interface IValueObject;
