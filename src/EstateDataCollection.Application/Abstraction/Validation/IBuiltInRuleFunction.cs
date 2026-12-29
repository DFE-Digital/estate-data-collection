namespace EstateDataCollection.Application.Validation.Functions;

/// <summary>
/// Engine-agnostic built-in function callable from expression quality rule engines (CEL, JsonLogic).
/// Auto-discovered via DI assembly scanning (mirroring <c>IBuiltInPipeline</c>).
/// Operates exclusively on plain CLR/JSON types (<c>string</c>, <c>long</c>, <c>double</c>, <c>bool</c>,
/// <c>List&lt;object?&gt;</c>, <c>Dictionary&lt;string, object?&gt;</c>, <c>null</c>).
/// </summary>
public interface IBuiltInRuleFunction
{
    RuleFunctionDescriptor Descriptor { get; }

    object? Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context);
}