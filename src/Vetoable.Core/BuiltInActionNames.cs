namespace Vetoable;

/// <summary>The names of the actions Vetoable itself brings, whatever the data adapter (ADR 0031): the take-back and the direct field edit.</summary>
public static class BuiltInActionNames
{
    public const string UpdateFields = UpdateFieldsAction.Name;
    public const string Revert = RevertAction.Name;

    /// <summary>Whether <paramref name="actionName"/> is one of Vetoable's own actions, not the app's and not a package's.</summary>
    public static bool Contains(string actionName) => actionName is UpdateFields or Revert;
}
