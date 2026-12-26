using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using OnlineContract.Data;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Tests run on SQLite with a schema generated from the EF model, so a mismatch between the model and the
/// real SQL Server schema (Database/schema.sql) is otherwise invisible. These tests compare the two directly.
/// </summary>
public class SchemaMappingTests
{
    private sealed record SchemaColumn(string Type, int? Length);

    private static string FindSchemaFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "Database", "schema.sql");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Database/schema.sql not found above " + AppContext.BaseDirectory);
    }

    private static Dictionary<string, Dictionary<string, SchemaColumn>> ParseSchema()
    {
        var tables = new Dictionary<string, Dictionary<string, SchemaColumn>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, SchemaColumn>? current = null;
        var createTable = new Regex(@"CREATE\s+TABLE\s+\[dbo\]\.\[(\w+)\]", RegexOptions.IgnoreCase);
        // Types appear both bracketed ("[nvarchar](50)") and bare ("nvarchar(255)", "datetime2"), sometimes without a space.
        var typedColumn = new Regex(@"^\s*\[(\w+)\]\s*\[?(\w+)\]?(?:\s*\((\d+|max)\))?", RegexOptions.IgnoreCase);
        var computedColumn = new Regex(@"^\s*\[(\w+)\]\s+AS\s", RegexOptions.IgnoreCase);

        foreach (var line in File.ReadLines(FindSchemaFile()))
        {
            var ct = createTable.Match(line);
            if (ct.Success)
            {
                current = new Dictionary<string, SchemaColumn>(StringComparer.OrdinalIgnoreCase);
                tables[ct.Groups[1].Value] = current;
                continue;
            }
            if (current == null) continue;
            if (Regex.IsMatch(line, @"^\s*(CONSTRAINT|\)\s*ON|\);?\s*$)", RegexOptions.IgnoreCase)) { current = null; continue; }

            var cc = computedColumn.Match(line);
            if (cc.Success)
            {
                current[cc.Groups[1].Value] = new SchemaColumn("computed", null);
                continue;
            }
            var tc = typedColumn.Match(line);
            if (tc.Success)
            {
                int? length = int.TryParse(tc.Groups[3].Value, out var n) ? n : null;
                current[tc.Groups[1].Value] = new SchemaColumn(tc.Groups[2].Value.ToLowerInvariant(), length);
            }
        }
        return tables;
    }

    private static IModel BuildModel()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        using var db = new AppDbContext(options);
        return db.Model;
    }

    private static IEnumerable<(IEntityType Entity, string Table, Dictionary<string, SchemaColumn> Columns)> MappedTables()
    {
        var schema = ParseSchema();
        foreach (var entity in BuildModel().GetEntityTypes())
        {
            var table = entity.GetTableName();
            if (table == null || !schema.TryGetValue(table, out var columns)) continue;
            yield return (entity, table, columns);
        }
    }

    [Fact]
    public void SchemaFile_IsParsed()
    {
        var schema = ParseSchema();
        Assert.Contains("password_reset_token", schema.Keys);
        Assert.Equal(20, schema["ax_user"]["phone_number"].Length);
        Assert.Equal(255, schema["scheduler_process"]["name"].Length);
        Assert.Contains("task_assigned_to_id", schema["approval_rule"].Keys);
        Assert.Equal("computed", schema["product_variant"]["size_key"].Type);
    }

    [Fact]
    public void EveryMappedColumn_ExistsInSchemaSql()
    {
        var missing = new List<string>();
        foreach (var (entity, table, columns) in MappedTables())
        {
            var storeObject = StoreObjectIdentifier.Table(table, entity.GetSchema());
            foreach (var property in entity.GetProperties())
            {
                var column = property.GetColumnName(storeObject);
                if (column != null && !columns.ContainsKey(column))
                    missing.Add($"{entity.ClrType.Name}.{property.Name} -> {table}.{column}");
            }
        }
        Assert.True(missing.Count == 0, "Columns mapped in EF but missing in Database/schema.sql:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void StringMaxLengths_DoNotExceedSchemaColumnLengths()
    {
        var tooLong = new List<string>();
        foreach (var (entity, table, columns) in MappedTables())
        {
            var storeObject = StoreObjectIdentifier.Table(table, entity.GetSchema());
            foreach (var property in entity.GetProperties().Where(p => p.ClrType == typeof(string)))
            {
                var column = property.GetColumnName(storeObject);
                var max = property.GetMaxLength();
                if (column == null || max == null || !columns.TryGetValue(column, out var c) || c.Length == null) continue;
                if (max > c.Length)
                    tooLong.Add($"{entity.ClrType.Name}.{property.Name}: model {max} > {table}.{column} {c.Type}({c.Length})");
            }
        }
        Assert.True(tooLong.Count == 0, "EF MaxLength larger than the database column:\n" + string.Join("\n", tooLong));
    }

    [Fact]
    public void PasswordResetToken_UsesSchemaColumnNames()
    {
        var entity = BuildModel().FindEntityType(typeof(OnlineContract.Models.PasswordResetToken))!;
        var table = StoreObjectIdentifier.Table("password_reset_token", entity.GetSchema());
        Assert.Equal("password_reset_token_id", entity.FindProperty(nameof(OnlineContract.Models.PasswordResetToken.Id))!.GetColumnName(table));
        Assert.Equal("expires_dt", entity.FindProperty(nameof(OnlineContract.Models.PasswordResetToken.ExpiryDt))!.GetColumnName(table));
    }
}
