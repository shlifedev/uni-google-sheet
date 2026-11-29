#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace HolySheet.Core.Schema
{
    public sealed class ColumnSchema
    {
        public const char GroupSeparator = '.';

        public ColumnSchema(string field, ColumnType type, ColumnRole role, string comment, Cell nameCell, IReadOnlyList<int> sourceIndexes)
        {
            Field = field;
            Type = type;
            Role = role;
            Comment = comment;
            NameCell = nameCell;
            SourceIndexes = sourceIndexes;
            int separator = field.IndexOf(GroupSeparator);
            Group = separator < 0 ? null : field.Substring(0, separator);
            Member = separator < 0 ? field : field.Substring(separator + 1);
        }

        public string Field { get; }

        public string? Group { get; }

        public string Member { get; }

        public ColumnType Type { get; }

        public ColumnRole Role { get; }

        public string Comment { get; }

        public Cell NameCell { get; }

        public IReadOnlyList<int> SourceIndexes { get; }

        public int StoredMemberCount => Type is { Kind: ColumnKind.Reference, IsOptional: true } ? 2 : 1;

        public string StorageName => Group == null ? StorageNameOf(Field) : StorageNameOf(Group) + "__" + char.ToLowerInvariant(Member[0]) + Member.Substring(1);

        public string HasStorageName => StorageName + "__has";

        public static string StorageNameOf(string name) => "_" + char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    public sealed class GroupSchema
    {
        public const string TypeSuffix = "Fields";

        public const string RowField = "_row";

        public GroupSchema(string name, int index, IReadOnlyList<int> columnIndexes)
        {
            Name = name;
            Index = index;
            ColumnIndexes = columnIndexes;
        }

        public string Name { get; }

        public int Index { get; }

        public IReadOnlyList<int> ColumnIndexes { get; }

        public string TypeName => Name + TypeSuffix;

        public string StorageName => HasStorageName(Name);

        public static string HasStorageName(string group) => ColumnSchema.StorageNameOf(group) + "__has";
    }

    public enum TableKind
    {
        Table,

        Config
    }

    public sealed class TableSchema
    {
        public string Name { get; }

        public TableKind Kind { get; }

        public string Location { get; }

        public string Comment { get; }

        public IReadOnlyList<ColumnSchema> Columns { get; }

        public IReadOnlyList<ColumnSchema> Keys { get; }

        public IReadOnlyList<ColumnSchema> Indexes { get; }

        public IReadOnlyList<GroupSchema> Groups { get; }

        public ColumnSchema? PrimaryKey => Keys.Count > 0 ? Keys[0] : null;

        public string Hash { get; internal set; } = "";

        public TableSchema(string name, TableKind kind, string location, IReadOnlyList<ColumnSchema> columns, string comment = "")
        {
            Name = name;
            Kind = kind;
            Location = location;
            Comment = comment;
            Columns = columns;
            Keys = columns.Where(column => column.Role == ColumnRole.Key).ToList();
            Indexes = columns.Where(column => column.Role == ColumnRole.Index).ToList();

            var groups = new List<GroupSchema>();
            var starts = new GroupSchema?[columns.Count];
            var members = new List<int>();
            for (int index = 0; index < columns.Count; index++)
            {
                string? groupName = columns[index].Group;
                if (groupName == null)
                {
                    continue;
                }

                if (index > 0 && columns[index - 1].Group == groupName)
                {
                    members.Add(index);
                    continue;
                }

                if (groups.Any(existing => existing.Name == groupName))
                {
                    throw new ArgumentException($"The columns of the group '{groupName}' of table '{name}' are not next to each other.", nameof(columns));
                }

                members = new List<int> { index };
                starts[index] = new GroupSchema(groupName, groups.Count, members);
                groups.Add(starts[index]!);
            }

            Groups = groups;
            _groupStarts = starts;
        }

        private readonly GroupSchema?[] _groupStarts;

        public GroupSchema? GroupStartingAt(int columnIndex) => _groupStarts[columnIndex];

        public GroupSchema? FindGroup(string name) => Groups.FirstOrDefault(group => group.Name == name);

        public string RowTypeName => Name + "Row";

        public string TableTypeName => Name + "Table";

        public string RefTypeName => Name + "Ref";

        public int StoredMemberCount => Columns.Sum(column => column.StoredMemberCount) + Groups.Count;
    }

    public sealed class RowData
    {
        public RowData(object[] values, Cell[] cells, bool[]? groups = null)
        {
            Values = values;
            Cells = cells;
            Groups = groups ?? Array.Empty<bool>();
        }

        public object[] Values { get; }

        public Cell[] Cells { get; }

        public bool[] Groups { get; }
    }

    public sealed class TableData
    {
        public TableData(TableSchema schema, List<RowData> rows)
        {
            Schema = schema;
            Rows = rows;
        }

        public TableSchema Schema { get; }

        public List<RowData> Rows { get; }
    }

    public static class SchemaHasher
    {
        public const int LayoutVersion = 1;

        public static string HashTable(TableSchema table, string serializer)
        {
            var builder = new StringBuilder();
            builder.Append("layout ").Append(LayoutVersion.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(serializer).Append('\n');
            AppendTable(builder, table);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ColumnSchema column in table.Columns)
            {
                if (column.Type.Enum is { } definition && seen.Add(definition.Name))
                {
                    AppendEnum(builder, definition);
                }
            }

            return Sha256Hex(builder.ToString());
        }

        public static string HashSet(IReadOnlyList<TableSchema> tables, IReadOnlyList<EnumDefinition> enums, string serializer)
        {
            var builder = new StringBuilder();
            builder.Append("layout ").Append(LayoutVersion.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(serializer).Append('\n');
            foreach (TableSchema table in tables)
            {
                AppendTable(builder, table);
            }

            foreach (EnumDefinition definition in enums)
            {
                AppendEnum(builder, definition);
            }

            return Sha256Hex(builder.ToString());
        }

        private static void AppendTable(StringBuilder builder, TableSchema table)
        {
            builder.Append("table ").Append(table.Name).Append(table.Kind == TableKind.Config ? " config" : "").Append('\n');
            for (int index = 0; index < table.Columns.Count; index++)
            {
                ColumnSchema column = table.Columns[index];
                if (table.GroupStartingAt(index) is { } group)
                {
                    builder.Append("  group ").Append(group.Name).Append('\n');
                }

                builder.Append("  column ").Append(column.Field).Append(' ').Append(column.Type.CanonicalName);
                builder.Append(column.Role switch { ColumnRole.Key => " key", ColumnRole.Index => " index", _ => "" });
                if (column.Type.Kind == ColumnKind.Reference)
                {
                    builder.Append(" -> ").Append(column.Type.KeyType!.CanonicalName);
                }

                builder.Append('\n');
            }
        }

        private static void AppendEnum(StringBuilder builder, EnumDefinition definition)
        {
            if (definition.IsText)
            {
                builder.Append("names ").Append(definition.Name).Append('\n');
                foreach (EnumMember member in definition.Members)
                {
                    builder.Append("  member ").Append(member.Name).Append(" \"").Append((member.Text ?? "").Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\"", "\\\"")).Append("\"\n");
                }

                return;
            }

            builder.Append("enum ").Append(definition.Name).Append(' ').Append(Scalars.CSharpName(definition.Underlying)).Append(definition.IsFlags ? " flags" : "").Append('\n');
            foreach (EnumMember member in definition.Members)
            {
                builder.Append("  member ").Append(member.Name).Append(' ').Append(member.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
        }

        public static string Sha256Hex(byte[] data)
        {
            using SHA256 sha256 = SHA256.Create();
            byte[] hash = sha256.ComputeHash(data);
            var builder = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
            {
                builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            }

            return builder.ToString();
        }

        public static string Sha256Hex(string text) => Sha256Hex(Encoding.UTF8.GetBytes(text));
    }
}
