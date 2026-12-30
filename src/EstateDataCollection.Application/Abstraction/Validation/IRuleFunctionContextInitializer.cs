namespace EstateDataCollection.Application.Validation.Functions;

/// <summary>
/// Optional per-submission scope hook that builds O(1) lookup indices and extra root bindings
/// once per submission pass (only when applicable to the active schema, adding 0 ms to other schemas).
/// </summary>
public interface IRuleFunctionContextInitializer
{
    void Initialize(RuleFunctionExecutionContext context);
}