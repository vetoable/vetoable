using System.Linq.Expressions;

namespace Vetoable.EntityFrameworkCore;

/// <summary>The members of the row a row-scope expression reads, as paths: "TenantId", "Parent.TenantId", "ShipTo.Country".</summary>
internal static class ScopeReads
{
    public static HashSet<string> Of(LambdaExpression scope)
    {
        var read = new Reader(scope.Parameters[0]);
        read.Visit(scope.Body);
        return read.Chains;
    }

    private sealed class Reader(ParameterExpression root) : ExpressionVisitor
    {
        public HashSet<string> Chains { get; } = new(StringComparer.Ordinal);

        protected override Expression VisitMember(MemberExpression node)
        {
            var names = new List<string>();
            Expression? at = node;
            while (at is MemberExpression m) { names.Insert(0, m.Member.Name); at = m.Expression; }
            if (at == root)
                for (var i = 1; i <= names.Count; i++) Chains.Add(string.Join('.', names.Take(i))); // every step: "Parent" and "Parent.TenantId"
            return base.VisitMember(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.Name == nameof(Microsoft.EntityFrameworkCore.EF.Property) && node.Arguments is [var x, ConstantExpression { Value: string name }] && x == root) Chains.Add(name);
            return base.VisitMethodCall(node);
        }
    }
}
