namespace Vetoable;

public sealed partial class ChangeSetService
{
    /// <summary>
    /// A direct edit that writes a money field is a Money change (ADR 0019 §4), from the model, whatever the field edit's own
    /// category: changing a price directly needs the approvals moving money needs.
    /// </summary>
    private ActionCall WithMoneyOfDirectEdit(ActionCall action, Diff diff) =>
        action.ActionName == UpdateFieldsAction.Name && action.Category == ActionCategory.Ordinary
        && diff.Changes.Any(c => semanticModel?.Entity(c.Entity) is { } e && c.Fields.Any(f => e.Fields.Any(x => x.Name == f.Field && x.Money)))
            ? action with { Category = ActionCategory.Money }
            : action;
}
