namespace NexoSferaApi.Filters;

/// <summary>
/// Marks a write action that applies the <c>branchSymbol</c> body field (the branch the document is created in, see
/// <c>RequestBranch</c>). Every other action refuses the field with 400 through <see cref="RequestBranchFieldFilter"/>, so
/// a document is never created in the key's branch while the client asked for another.
/// </summary>
/// <remarks>
/// Adding the field to another endpoint means: the code that creates the document in the branch and checks it before the
/// number and before <c>Zapisz()</c>, this attribute on the action, and the path in <c>RequestBranch.SupportedEndpoints</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AppliesRequestBranchAttribute : Attribute
{
}
