using EstateDataCollection.Common;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record LifecycleTagViewModel(
    string Text,
    string CssClass)
{
    public SchemaLifecycleState? Key { get; init; }

    private static string ResolveModifier(SchemaLifecycleState state)
    {
        return state switch
        {
            SchemaLifecycleState.Active => "govuk-tag--green",
            SchemaLifecycleState.Scheduled => "govuk-tag--blue",
            SchemaLifecycleState.Validated => "govuk-tag--purple",
            SchemaLifecycleState.Unvalidated or SchemaLifecycleState.Deprecated => "govuk-tag--yellow",
            SchemaLifecycleState.Invalid or SchemaLifecycleState.Retired => "govuk-tag--red",
            SchemaLifecycleState.Deleted or SchemaLifecycleState.Draft => "govuk-tag--grey",
            _ => "govuk-tag--grey"
        };
    }

    public static LifecycleTagViewModel From(Node<SchemaLifecycleState>? state, string? fallbackText = null)
    {
        if (state is null)
        {
            var text = string.IsNullOrWhiteSpace(fallbackText)
                ? AdminUiMessages.LifecycleStateUndetermined
                : fallbackText.Trim();
            return new LifecycleTagViewModel(text, "govuk-tag govuk-tag--grey");
        }

        var label = string.IsNullOrWhiteSpace(state.Name)
            ? state.Key.ToString()
            : state.Name.Trim();
        var modifier = ResolveModifier(state.Key);
        return new LifecycleTagViewModel(label, $"govuk-tag {modifier}") { Key = state.Key };
    }

    public static LifecycleTagViewModel From(SchemaLifecycleState state)
    {
        return From(state.ToNode());
    }
}
