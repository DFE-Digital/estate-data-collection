namespace EstateDataCollection.Common.Markers;

public interface IOption<TSelf> where TSelf : class, IOption<TSelf>
{
    static abstract string SectionName { get; }

    /// <summary>
    /// When true (default), options are validated eagerly on host startup via <c>ValidateOnStart</c>.
    /// Set to false for options whose misconfiguration must still allow Azure Functions hosts to boot,
    /// sync triggers, and serve anonymous health endpoints while failing closed on protected requests at runtime.
    /// </summary>
    static virtual bool ValidateOnStart => true;
}
