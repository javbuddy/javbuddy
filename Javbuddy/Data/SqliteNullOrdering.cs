using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
#pragma warning disable EF1001 // Npgsql's SQL generator is internal API; this derives from it to change one clause only.
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Internal;

namespace Javbuddy.Data;

/// <summary>
/// Makes Postgres sort NULL where SQLite does: below every value (first ascending, last descending), where Postgres's
/// own default is the reverse. The app's sorts were written against SQLite's order (an undated movie sorts as the
/// oldest, a queued task run after a started one), so this keeps every nullable sort meaning the same on both providers.
/// Only a nullable column gets the <c>NULLS</c> clause: on a NOT NULL one it changes nothing, and Postgres can only walk
/// an index in an order whose <c>NULLS</c> placement matches the index's, so adding it there would turn indexed, paged
/// sorts into full sorts. (Npgsql's own reverse-null-ordering switch adds it everywhere, so it isn't used.)
/// </summary>
public sealed class SqliteNullOrderingQuerySqlGeneratorFactory(
    QuerySqlGeneratorDependencies dependencies,
    IRelationalTypeMappingSource typeMappingSource) : IQuerySqlGeneratorFactory
{
    private static readonly Version ServerVersion = new(PostgresAppDbContext.MinimumServerVersion, 0);

    public QuerySqlGenerator Create() => new Generator(dependencies, typeMappingSource);

    private sealed class Generator(QuerySqlGeneratorDependencies dependencies, IRelationalTypeMappingSource typeMappingSource)
        : NpgsqlQuerySqlGenerator(dependencies, typeMappingSource, reverseNullOrderingEnabled: false, ServerVersion)
    {
        protected override Expression VisitOrdering(OrderingExpression orderingExpression)
        {
            var result = base.VisitOrdering(orderingExpression);
            if (orderingExpression.Expression is ColumnExpression { IsNullable: true })
            {
                Sql.Append(orderingExpression.IsAscending ? " NULLS FIRST" : " NULLS LAST");
            }
            return result;
        }
    }
}
