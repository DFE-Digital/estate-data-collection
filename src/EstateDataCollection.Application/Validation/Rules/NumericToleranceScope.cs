namespace EstateDataCollection.Application.Validation.Rules;

/// <summary>
/// Async-flow ambient override for numeric comparison tolerance, allowing schema-level
/// <see cref="Domain.Schema.SchemaValidationPolicy.NumericToleranceOverride"/> to flow into
/// quality rule engines without breaking existing engine signatures or thread-safety.
/// </summary>
public static class NumericToleranceScope
{
    private static readonly AsyncLocal<double?> CurrentTolerance = new();

    public static double? Current => CurrentTolerance.Value;

    public static Scope Push(double? tolerance)
    {
        var previous = CurrentTolerance.Value;
        if (Nullable.Equals(previous, tolerance))
        {
            return default;
        }

        CurrentTolerance.Value = tolerance;
        return new Scope(previous, active: true);
    }

    public readonly struct Scope(double? previous, bool active) : IDisposable
    {
        public void Dispose()
        {
            if (active)
            {
                CurrentTolerance.Value = previous;
            }
        }
    }
}
