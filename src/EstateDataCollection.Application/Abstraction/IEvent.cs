namespace EstateDataCollection.Application.Abstraction;

/// <summary>
/// Minimal event contract used to trigger workflow pipelines and decouple event emitters
/// from the underlying trigger and dispatch mechanics (in-process direct lookup, queued fan-out,
/// or future external event buses).
/// </summary>
public interface IEvent
{
    /// <summary>
    /// Canonical event name matched against registered pipeline triggers.
    /// Defaults to the concrete runtime event type name.
    /// </summary>
    string EventName => GetType().Name;
}
