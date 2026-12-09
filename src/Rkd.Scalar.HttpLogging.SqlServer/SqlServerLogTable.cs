using System.Data;
using System.Text;

namespace Rkd.Scalar.HttpLogging.SqlServer
{
    /// <summary>A column of a log table and how its value is read from an entry.</summary>
    internal sealed record SqlServerLogColumn<TEntry>(string Name, SqlDbType Type, int Size, bool Nullable, Func<TEntry, object?> Value);

    /// <summary>What the HTTP log and the application log tables have in common: the creation script.</summary>
    internal static class SqlServerLogTable
    {
        /// <summary>The script that creates the table (and its schema), with an identity key and the indexes given.</summary>
        public static string CreateScript<TEntry>(string table, IEnumerable<SqlServerLogColumn<TEntry>> columns, params string[] indexes)
        {
            var name = SqlTableName.Parse(table);
            var sql = new StringBuilder();

            sql.Append("IF SCHEMA_ID(N'").Append(name.SchemaLiteral).Append("') IS NULL EXEC(N'CREATE SCHEMA ")
               .Append(name.QuotedSchema.Replace("'", "''", StringComparison.Ordinal)).AppendLine("');");

            sql.Append("IF OBJECT_ID(N'").Append(name.QuotedLiteral).AppendLine("', N'U') IS NULL");
            sql.AppendLine("BEGIN");
            sql.Append("    CREATE TABLE ").Append(name.Quoted).AppendLine(" (");
            sql.AppendLine("        [Id] BIGINT IDENTITY(1,1) NOT NULL,");

            foreach (var column in columns)
            {
                sql.Append("        [").Append(column.Name).Append("] ").Append(SqlType(column))
                   .Append(column.Nullable ? " NULL" : " NOT NULL").AppendLine(",");
            }

            sql.Append("        CONSTRAINT [PK_").Append(name.IndexSuffix).AppendLine("] PRIMARY KEY CLUSTERED ([Id])");
            sql.AppendLine("    );");

            foreach (var index in indexes)
            {
                sql.Append("    CREATE INDEX [IX_").Append(name.IndexSuffix).Append('_').Append(index).Append("] ON ")
                   .Append(name.Quoted).Append(" ([").Append(index).AppendLine("]);");
            }

            sql.AppendLine("END;");

            return sql.ToString();
        }

        private static string SqlType<TEntry>(SqlServerLogColumn<TEntry> column) => column.Type switch
        {
            SqlDbType.NVarChar => column.Size < 0 ? "NVARCHAR(MAX)" : $"NVARCHAR({column.Size})",
            SqlDbType.VarChar => column.Size < 0 ? "VARCHAR(MAX)" : $"VARCHAR({column.Size})",
            SqlDbType.DateTimeOffset => "DATETIMEOFFSET(7)",
            SqlDbType.Float => "FLOAT",
            SqlDbType.Int => "INT",
            SqlDbType.BigInt => "BIGINT",
            SqlDbType.Bit => "BIT",
            _ => throw new NotSupportedException(column.Type.ToString())
        };
    }
}
