namespace NexoSferaApi.Filters;

/// <summary>
/// Marks a write action that applies the <c>documentNumberExtension</c> body field (the manual extension of a stated
/// number, see <c>DocumentNumberExtension</c>). Every other action refuses the field with 400 through
/// <see cref="DocumentNumberExtensionFieldFilter"/>, also those that apply <c>documentNumber</c>: a number taken without
/// its extension lands in another counter.
/// </summary>
/// <remarks>
/// Adding the field to another request means: the code that applies it, this attribute on the action, and the endpoint
/// in <c>DocumentNumberExtension.SupportedEndpoints</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AppliesDocumentNumberExtensionAttribute : Attribute
{
}
