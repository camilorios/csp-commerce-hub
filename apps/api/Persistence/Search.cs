using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Persistence;

/// <summary>
/// Case-insensitive substring search (Diagnóstico BE-02). On PostgreSQL it uses ILIKE, served by pg_trgm GIN indexes
/// instead of a full scan of lower(column); other providers (SQLite in tests) fall back to lower(...) LIKE.
/// </summary>
public static class Search
{
    /// <summary>LIKE pattern matching <paramref name="term"/> anywhere, with %, _ and \ escaped.</summary>
    public static string ContainsPattern(string term) =>
        "%" + term.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    /// <summary>Rows where any of the given text columns contains the term, ignoring case.</summary>
    public static IQueryable<T> WhereAnyContains<T>(this IQueryable<T> query, DbContext db, string term, params Expression<Func<T, string?>>[] columns)
    {
        var pattern = ContainsPattern(term);
        var lowered = ContainsPattern(term.ToLowerInvariant());
        var npgsql = db.Database.IsNpgsql();
        var row = Expression.Parameter(typeof(T), "row");
        Expression? any = null;
        foreach (var column in columns)
        {
            var value = new ParameterReplacer(column.Parameters[0], row).Visit(column.Body);
            var match = npgsql
                ? (Expression)Expression.Call(typeof(NpgsqlDbFunctionsExtensions), nameof(NpgsqlDbFunctionsExtensions.ILike), Type.EmptyTypes,
                    Expression.Constant(EF.Functions), value, Expression.Constant(pattern), Expression.Constant("\\"))
                : Expression.Call(typeof(DbFunctionsExtensions), nameof(DbFunctionsExtensions.Like), Type.EmptyTypes,
                    Expression.Constant(EF.Functions), Expression.Call(value, nameof(string.ToLower), Type.EmptyTypes), Expression.Constant(lowered),
                    Expression.Constant("\\"));
            // Nullable columns never match when null.
            var guarded = Expression.AndAlso(Expression.NotEqual(value, Expression.Constant(null, typeof(string))), match);
            any = any is null ? guarded : Expression.OrElse(any, guarded);
        }
        return any is null ? query : query.Where(Expression.Lambda<Func<T, bool>>(any, row));
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
