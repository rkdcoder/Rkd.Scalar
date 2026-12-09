using System.Text;
using System.Text.Json;

namespace Rkd.Scalar.HttpLogging.Postgres
{
    internal enum PostgresColumnKind { Text, Timestamp, Double, Int, BigInt, Bool, Json }

    /// <summary>A column of a log table and how its value is read from an entry.</summary>
    internal sealed record PostgresLogColumn<TEntry>(string Name, PostgresColumnKind Kind, bool Nullable, Func<TEntry, object?> Value);

    /// <summary>What the HTTP log and the application log tables have in common: the creation script and the JSON values.</summary>
    internal static class PostgresLogTable
    {
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

        /// <summary>The script that creates the table (and its schema), with an identity key and the indexes given.</summary>
        public static string CreateScript<TEntry>(string table, IEnumerable<PostgresLogColumn<TEntry>> columns, params string[] indexes)
        {
            var name = PostgresTableName.Parse(table);
            var sql = new StringBuilder();

            if (name.Schema != "public")
                sql.Append("CREATE SCHEMA IF NOT EXISTS ").Append(name.QuotedSchema).AppendLine(";");

            sql.Append("CREATE TABLE IF NOT EXISTS ").Append(name.Quoted).AppendLine(" (");
            sql.AppendLine("    \"id\" bigint GENERATED ALWAYS AS IDENTITY NOT NULL,");

            foreach (var column in columns)
            {
                sql.Append("    \"").Append(column.Name).Append("\" ").Append(SqlType(column.Kind))
                   .Append(column.Nullable ? " NULL" : " NOT NULL").AppendLine(",");
            }

            sql.Append("    CONSTRAINT \"pk_").Append(name.IndexSuffix).AppendLine("\" PRIMARY KEY (\"id\")");
            sql.AppendLine(");");

            foreach (var index in indexes)
            {
                // Identifiers are limited to 63 characters: cut the table part, never the column.
                var suffix = name.IndexSuffix;
                var room = 63 - "ix_".Length - 1 - index.Length;

                if (suffix.Length > room)
                    suffix = suffix[..room];

                sql.Append("CREATE INDEX IF NOT EXISTS \"ix_").Append(suffix).Append('_').Append(index).Append("\" ON ")
                   .Append(name.Quoted).Append(" (\"").Append(index).AppendLine("\");");
            }

            return sql.ToString();
        }

        private static string SqlType(PostgresColumnKind kind) => kind switch
        {
            PostgresColumnKind.Text => "text",
            PostgresColumnKind.Timestamp => "timestamptz",
            PostgresColumnKind.Double => "double precision",
            PostgresColumnKind.Int => "integer",
            PostgresColumnKind.BigInt => "bigint",
            PostgresColumnKind.Bool => "boolean",
            PostgresColumnKind.Json => "jsonb",
            _ => throw new NotSupportedException(kind.ToString())
        };

        /// <summary>JSON text without the <c>\u0000</c> escape: <c>jsonb</c> rejects it and would reject the whole batch.</summary>
        public static string Serialize<T>(T value)
        {
            const string nul = "\\u0000";

            var json = JsonSerializer.Serialize(value, Json);
            var at = json.IndexOf(nul, StringComparison.Ordinal);

            if (at < 0)
                return json;

            var result = new StringBuilder(json.Length);
            var last = 0;

            for (; at >= 0; at = json.IndexOf(nul, at + 1, StringComparison.Ordinal))
            {
                var backslashes = 0;

                while (at - 1 - backslashes >= 0 && json[at - 1 - backslashes] == '\\')
                    backslashes++;

                // An odd run of backslashes means this one is escaped (a literal "\u0000" text), not a NUL.
                if (backslashes % 2 == 1 || at < last)
                    continue;

                result.Append(json, last, at - last);
                last = at + nul.Length;
            }

            return result.Append(json, last, json.Length - last).ToString();
        }
    }
}
