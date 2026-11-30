namespace EstateDataCollection.Common.Markers;

/// <summary>
/// Runtime validator for options that opt out of eager startup failure (<c>IOption&lt;T&gt;.ValidateOnStart == false</c>)
/// so Azure Functions hosts can always boot, sync triggers, and serve anonymous health routes while failing closed
/// on protected requests at runtime when configuration is incomplete or invalid.
/// </summary>
public interface IRuntimeOptionsValidator<in TOptions> where TOptions : class
{
    bool TryValidate(TOptions options, out IReadOnlyList<string> failures);
}
