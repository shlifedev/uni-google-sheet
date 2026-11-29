using HolySheet.Core;
using HolySheet.Core.Schema;

namespace HolySheet.Tests;

public class GroupTests
{
    private static readonly Sheet Thing = Sheets.Of("Thing", "Key<string>\nId\n\nbranch\nstone\n");

    private static Sheet Prop(string csv) => Sheets.Of("Prop", csv);

    [Fact]
    public void Dotted_field_names_make_one_group_that_a_row_fills_or_leaves_empty()
    {
        BuildResult result = Sheets.Build(Thing, Prop("Key<string>,string,Ref<Thing>,int\nId,Name,Drop.Thing,Drop.Amount\n,,What it drops,How many\ntree,Tree,branch,2\nbush,Bush,,\n"));
        Assert.True(result.Success, Sheets.Errors(result));

        TableData prop = result.Tables.Single(table => table.Schema.Name == "Prop");
        GroupSchema drop = Assert.Single(prop.Schema.Groups);
        Assert.Equal("Drop", drop.Name);
        Assert.Equal("DropFields", drop.TypeName);
        Assert.Equal([2, 3], drop.ColumnIndexes);
        Assert.Equal(["Id", "Name", "Drop.Thing", "Drop.Amount"], prop.Schema.Columns.Select(column => column.Field));
        Assert.Equal(["Thing", "Amount"], drop.ColumnIndexes.Select(index => prop.Schema.Columns[index].Member));
        Assert.Equal(5, prop.Schema.StoredMemberCount);

        Assert.Equal([true], prop.Rows[0].Groups);
        Assert.Equal(new RefValue(true, "branch"), prop.Rows[0].Values[2]);
        Assert.Equal(2, prop.Rows[0].Values[3]);
        Assert.Equal([false], prop.Rows[1].Groups);
        Assert.Equal(RefValue.None, prop.Rows[1].Values[2]);
        Assert.Equal(0, prop.Rows[1].Values[3]);
    }

    [Fact]
    public void The_row_class_gets_a_nullable_property_and_a_nested_type()
    {
        BuildResult result = Sheets.Build(Thing, Prop("Key<string>,Ref<Thing>,int,Ref<Thing>?,int[]\nId,Drop.Thing,Drop.Amount,Drop.Rare,Drop.Rolls\n,What it drops,How many,,\ntree,branch,2,,\n"));
        Assert.True(result.Success, Sheets.Errors(result));
        string code = result.Output!.CodeFiles["PropRow.g.cs"];

        Assert.Contains("""
                    [MemoryPackInclude, MemoryPackOrder(0)] private string _id = "";
                    [MemoryPackInclude, MemoryPackOrder(1)] private bool _drop__has;
                    [MemoryPackInclude, MemoryPackOrder(2)] private string _drop__thing = "";
                    [MemoryPackInclude, MemoryPackOrder(3)] private int _drop__amount;
                    [MemoryPackInclude, MemoryPackOrder(4)] private bool _drop__rare__has;
                    [MemoryPackInclude, MemoryPackOrder(5)] private string _drop__rare = "";
                    [MemoryPackInclude, MemoryPackOrder(6)] private int[] _drop__rolls = Array.Empty<int>();

            """, code);
        Assert.Contains("        [MemoryPackIgnore] public DropFields? Drop => _drop__has ? new DropFields(this) : null;\n", code);
        Assert.Contains("""
                    public readonly struct DropFields
                    {
                        private readonly PropRow _row;

                        internal DropFields(PropRow row)
                        {
                            _row = row;
                        }

                        /// <summary>What it drops</summary>
                        public ThingRef Thing => new ThingRef(true, _row._drop__thing);

                        /// <summary>How many</summary>
                        public int Amount => _row._drop__amount;

                        public ThingRef Rare => new ThingRef(_row._drop__rare__has, _row._drop__rare);

                        public global::HolySheet.ReadOnlyArray<int> Rolls => new global::HolySheet.ReadOnlyArray<int>(_row._drop__rolls);
                    }
                }
            }

            """, code);
        Assert.DoesNotContain("public ThingRef Thing => new ThingRef(true, _drop__thing)", code);
    }

    [Fact]
    public void The_columns_of_a_group_are_stored_together_wherever_the_sheet_puts_them()
    {
        BuildResult result = Sheets.Build(Thing,
            Prop("Key<string>,Ref<Thing>,string\nId,Drop.Thing,Name\n,,\ntree,branch,Tree\nbush,,Bush\n"),
            Sheets.Of("Prop.Col.Balance", "Key<string>,int,int\nId,Hp,Drop.Amount\n,,\ntree,5,2\n"));
        Assert.True(result.Success, Sheets.Errors(result));
        TableData prop = result.Tables.Single(table => table.Schema.Name == "Prop");
        Assert.Equal(["Id", "Drop.Thing", "Drop.Amount", "Name", "Hp"], prop.Schema.Columns.Select(column => column.Field));
        Assert.Equal([true], prop.Rows[0].Groups);
        Assert.Equal([false], prop.Rows[1].Groups);
    }

    [Fact]
    public void A_group_that_is_only_partly_filled_is_an_error_at_the_empty_cell()
    {
        BuildResult result = Sheets.Build(Thing, Prop("Key<string>,Ref<Thing>,int\nId,Drop.Thing,Drop.Amount\n,,\ntree,branch,\nbush,,3\n"));
        Assert.False(result.Success);
        Assert.Equal(["Book / Prop!C4", "Book / Prop!B5"], result.Diagnostics.Items.Select(item => item.Location));
        Assert.Contains("'Drop' is filled in on this row, but 'Drop.Amount' is empty.", result.Diagnostics.Items[0].Message);
        Assert.Contains("'Drop' is filled in on this row, but 'Drop.Thing' is empty.", result.Diagnostics.Items[1].Message);
        Assert.Contains("Fill in every Drop.* cell of the row, or leave them all empty.", result.Diagnostics.Items[0].Hint);
    }

    [Fact]
    public void Optional_references_and_arrays_may_stay_empty_in_a_filled_group()
    {
        BuildResult result = Sheets.Build(Thing, Prop("Key<string>,int,Ref<Thing>?,int[]\nId,Drop.Amount,Drop.Rare,Drop.Rolls\n,,,\ntree,2,,\nrock,1,stone,\"1,2\"\nbush,,,\nmoss,0,,[]\n"));
        Assert.True(result.Success, Sheets.Errors(result));
        TableData prop = result.Tables.Single(table => table.Schema.Name == "Prop");
        Assert.Equal([true, true, false, true], prop.Rows.Select(row => row.Groups[0]));
        Assert.Equal(RefValue.None, prop.Rows[0].Values[2]);
        Assert.Empty((object[])prop.Rows[0].Values[3]);
        Assert.Equal(new object[] { 1, 2 }, (object[])prop.Rows[1].Values[3]);
        Assert.Equal(0, prop.Rows[3].Values[1]);
    }

    [Fact]
    public void A_missing_reference_inside_a_group_is_still_checked()
    {
        BuildResult result = Sheets.Build(Thing, Prop("Key<string>,Ref<Thing>,int\nId,Drop.Thing,Drop.Amount\n,,\ntree,gold,1\nbush,,\n"));
        Assert.False(result.Success);
        Diagnostic error = Assert.Single(result.Diagnostics.Items);
        Assert.Equal("Book / Prop!B4", error.Location);
        Assert.Contains("The table 'Thing' has no row with key 'gold'", error.Message);
    }

    [Fact]
    public void Child_sheets_and_config_sheets_take_groups_too()
    {
        BuildResult result = Sheets.Build(Thing,
            Prop("Key<string>,Ref<Thing>,int\nId,Drop.Thing,Drop.Amount\n,,\ntree,branch,2\n"),
            Sheets.Of("Prop.Rocks", "int,Key<string>,Ref<Thing>\nDrop.Amount,Id,Drop.Thing\n,,\n3,rock,stone\n,pebble,\n"),
            Sheets.Of("Game.Config", "Ref<Thing>,Start.Thing,,branch\nint,Start.Amount,,5\nint,MaxLevel,,60\n"));
        Assert.True(result.Success, Sheets.Errors(result));
        TableData prop = result.Tables.Single(table => table.Schema.Name == "Prop");
        Assert.Equal([true, true, false], prop.Rows.Select(row => row.Groups[0]));
        Assert.Equal(3, prop.Rows[1].Values[2]);
        TableData game = result.Tables.Single(table => table.Schema.Name == "Game");
        Assert.Equal("StartFields", Assert.Single(game.Schema.Groups).TypeName);
        Assert.Equal([true], game.Rows.Single().Groups);
    }

    [Theory]
    [InlineData("Key<string>,int\nId,A.B.C\n,\nx,1\n", "'A.B.C' has more than one dot")]
    [InlineData("Key<string>,int\nId,Drop.\n,\nx,1\n", "'Drop.' cannot be used as a field name")]
    [InlineData("Key<string>,int\nId,.Amount\n,\nx,1\n", "'.Amount' cannot be used as a field name")]
    [InlineData("Key<string>,int\nId,Drop.class\n,\nx,1\n", "'Drop.class' cannot be used as a field name")]
    [InlineData("Key<string>,Key<int>\nId,Drop.Code\n,\nx,1\n", "'Drop.Code' is in the group 'Drop', so it cannot be a key or an index")]
    [InlineData("Key<string>,Index<int>\nId,Drop.Tier\n,\nx,1\n", "'Drop.Tier' is in the group 'Drop', so it cannot be a key or an index")]
    [InlineData("Key<string>,int,int\nId,Drop.Amount,Drop.Amount\n,,\nx,1,2\n", "a column of a group cannot repeat")]
    [InlineData("Key<string>,int,int\nId,Drop.Amount,Drop.amount\n,,\nx,1,2\n", "The fields 'Drop.Amount' and 'Drop.amount' differ only by letter case")]
    [InlineData("Key<string>,int,int\nId,Drop.Amount,drop.Thing\n,,\nx,1,2\n", "The names 'Drop' and 'drop' differ only by letter case")]
    [InlineData("Key<string>,int,int\nId,Drop,Drop.Amount\n,,\nx,1,2\n", "'Drop' is used both as a field and as a group")]
    [InlineData("Key<string>,int,int\nId,Drop.Amount,Drop\n,,\nx,1,2\n", "'Drop' is used both as a field and as a group")]
    [InlineData("Key<string>,int,int\nId,Drop.Amount,DropFields\n,,\nx,1,2\n", "'Drop.*' and 'DropFields' both need the name 'DropFields' in the generated row class")]
    [InlineData("Key<string>,int,int\nId,Drop.Amount,DropFields.Amount\n,,\nx,1,2\n", "both need the name 'DropFields' in the generated row class")]
    [InlineData("Key<string>,int\nId,ToString.Amount\n,\nx,1\n", "'ToString' is a name the generated row class already uses")]
    [InlineData("Key<string>,int\nId,PropRow.Amount\n,\nx,1\n", "'PropRow' is a name the generated row class already uses")]
    [InlineData("Key<string>,int\nId,Drop.Equals\n,\nx,1\n", "'Equals' is a name the generated type 'DropFields' already uses")]
    [InlineData("Key<string>,int\nId,Drop.DropFields\n,\nx,1\n", "'DropFields' is a name the generated type 'DropFields' already uses")]
    [InlineData("Key<string>,int\nId,Drop._row\n,\nx,1\n", "'_row' is a name the generated type 'DropFields' already uses")]
    public void Group_mistakes_are_errors(string sheet, string expected)
    {
        BuildResult result = Sheets.Build(Prop(sheet));
        Assert.False(result.Success);
        Assert.Contains(expected, Sheets.Errors(result));
    }

    [Theory]
    [InlineData("Key<string>,Ref<Thing>?,bool\nId,Item,Item__has\n,,\nx,,1\n", "'Item' and 'Item__has' both need the name '_item__has'")]
    [InlineData("Key<string>,int,int\nId,Price,_price\n,,\nx,1,2\n", "'Price' and '_price' both need the name '_price'")]
    public void Fields_whose_generated_names_collide_are_errors(string sheet, string expected)
    {
        BuildResult result = Sheets.Build(Thing, Prop(sheet));
        Assert.False(result.Success);
        Assert.Contains(expected, Sheets.Errors(result));
    }

    [Fact]
    public void A_table_without_groups_keeps_its_schema_hash()
    {
        BuildResult result = Sheets.Build(Thing, Prop("Key<string>,Ref<Thing>?,int\nId,DropThing,DropAmount\n,,\ntree,branch,2\n"));
        Assert.True(result.Success, Sheets.Errors(result));
        TableSchema schema = result.Tables.Single(table => table.Schema.Name == "Prop").Schema;
        Assert.Empty(schema.Groups);
        Assert.Equal(SchemaHasher.Sha256Hex("layout 1 memorypack\ntable Prop\n  column Id string key\n  column DropThing Ref<Thing>? -> string\n  column DropAmount int\n"), schema.Hash);
    }

    [Fact]
    public void A_group_changes_the_schema_hash_of_its_table()
    {
        BuildResult result = Sheets.Build(Thing, Prop("Key<string>,Ref<Thing>,int\nId,Drop.Thing,Drop.Amount\n,,\ntree,branch,2\n"));
        Assert.True(result.Success, Sheets.Errors(result));
        TableSchema schema = result.Tables.Single(table => table.Schema.Name == "Prop").Schema;
        Assert.Equal(SchemaHasher.Sha256Hex("layout 1 memorypack\ntable Prop\n  column Id string key\n  group Drop\n  column Drop.Thing Ref<Thing> -> string\n  column Drop.Amount int\n"), schema.Hash);
    }

    [Fact]
    public void A_validator_can_ask_whether_a_row_fills_a_group()
    {
        BuildResult result = TableBuild.Run(Sheets.Config(), new TableBuildOptions
        {
            Sources = [new HolySheet.Core.Sources.MemoryWorkbookSource(new Workbook("Book", [Thing, Prop("Key<string>,bool,Ref<Thing>,int\nId,IsWalkable,Drop.Thing,Drop.Amount\n,,,\ntree,0,branch,2\ngate,1,,\nmoss,1,branch,1\n")]))],
            ValidatorTypes = [typeof(HarvestValidator)]
        });
        Assert.False(result.Success);
        Diagnostic error = Assert.Single(result.Diagnostics.Items);
        Assert.Equal("Book / Prop!B6", error.Location);
        Assert.Equal("moss can be harvested for 1, so it cannot be walkable.", error.Message);
    }

    public sealed class HarvestValidator : ITableValidator
    {
        public void Validate(ValidationContext context)
        {
            foreach (ValidationRow row in context.Table("Prop").Rows)
            {
                if (row.Has("Drop") && row.Get<bool>("IsWalkable"))
                {
                    context.Error(row, "IsWalkable", $"{row.Get<string>("Id")} can be harvested for {row.Get<int>("Drop.Amount")}, so it cannot be walkable.");
                }
            }
        }
    }
}
