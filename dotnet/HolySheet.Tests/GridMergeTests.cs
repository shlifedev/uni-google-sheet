using HolySheet.Core.Sources;

namespace HolySheet.Tests;

public class GridMergeTests
{
    private static string[][] G(params string[] rows) => rows.Select(row => row.Length == 0 ? [] : row.Split(',')).ToArray();

    private static readonly string[][] Origin = G("Id,Name,Level", "1,Sword,1", "2,Shield,3");

    [Fact]
    public void Equal_sides_are_in_sync_whatever_the_base_says()
    {
        string[][] same = G("Id,Name,Level", "1,Axe,1", "2,Shield,3");
        GridMergeResult result = GridMerge.Merge(Origin, same, G("Id,Name,Level", "1,Axe,1", "2,Shield,3"));
        Assert.True(GridMerge.AreEqual(same, result.Merged));
        Assert.Empty(result.Conflicts);
        Assert.False(result.ShapeConflict);
        Assert.False(result.LocalAhead);
        Assert.False(result.RemoteAhead);
    }

    [Fact]
    public void A_local_change_with_Google_untouched_takes_local()
    {
        string[][] local = G("Id,Name,Level", "1,Axe,1", "2,Shield,3");
        GridMergeResult result = GridMerge.Merge(Origin, local, Origin);
        Assert.True(GridMerge.AreEqual(local, result.Merged));
        Assert.True(result.LocalAhead);
        Assert.False(result.RemoteAhead);
        Assert.False(result.ShapeConflict);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public void A_change_on_Google_with_local_untouched_takes_remote_and_has_nothing_to_push()
    {
        string[][] remote = G("Id,Name,Level", "1,Sword,1", "2,Shield,9", "3,Bow,2");
        GridMergeResult result = GridMerge.Merge(Origin, Origin, remote);
        Assert.True(GridMerge.AreEqual(remote, result.Merged));
        Assert.False(result.LocalAhead);
        Assert.True(result.RemoteAhead);
        Assert.False(result.ShapeConflict);
    }

    [Fact]
    public void Both_sides_changing_different_cells_of_one_size_keep_both_changes()
    {
        GridMergeResult result = GridMerge.Merge(Origin, G("Id,Name,Level", "1,Axe,1", "2,Shield,3"), G("Id,Name,Level", "1,Sword,1", "2,Shield,9"));
        Assert.True(GridMerge.AreEqual(G("Id,Name,Level", "1,Axe,1", "2,Shield,9"), result.Merged));
        Assert.Empty(result.Conflicts);
        Assert.False(result.ShapeConflict);
        Assert.True(result.LocalAhead);
        Assert.True(result.RemoteAhead);
    }

    [Fact]
    public void Both_sides_changing_one_cell_to_the_same_value_is_not_a_conflict()
    {
        GridMergeResult result = GridMerge.Merge(Origin, G("Id,Name,Level", "1,Axe,1", "2,Shield,3"), G("Id,Name,Level", "1,Axe,1", "2,Shield,9"));
        Assert.Empty(result.Conflicts);
        Assert.True(GridMerge.AreEqual(G("Id,Name,Level", "1,Axe,1", "2,Shield,9"), result.Merged));
    }

    [Fact]
    public void Both_sides_changing_one_cell_to_different_values_is_a_conflict_that_names_the_cell_and_all_three_values()
    {
        GridMergeResult result = GridMerge.Merge(Origin, G("Id,Name,Level", "1,Axe,1", "2,Shield,3"), G("Id,Name,Level", "1,Bow,1", "2,Shield,3"));
        CellConflict conflict = Assert.Single(result.Conflicts);
        Assert.Equal(1, conflict.Row);
        Assert.Equal(1, conflict.Column);
        Assert.Equal("B2", conflict.A1);
        Assert.Equal("Sword", conflict.Base);
        Assert.Equal("Axe", conflict.Local);
        Assert.Equal("Bow", conflict.Remote);
        Assert.True(result.HasConflict);
        Assert.False(result.ShapeConflict);
    }

    [Fact]
    public void Both_sides_changing_with_different_sizes_is_a_shape_conflict_and_nothing_is_merged_by_cell()
    {
        GridMergeResult result = GridMerge.Merge(Origin, G("Id,Name,Level", "1,Axe,1", "2,Shield,3"), G("Id,Name,Level", "1,Sword,1", "2,Shield,3", "3,Bow,2"));
        Assert.True(result.ShapeConflict);
        Assert.Empty(result.Conflicts);

        GridMergeResult wider = GridMerge.Merge(Origin, G("Id,Name,Level", "1,Axe,1", "2,Shield,3"), G("Id,Name,Level,Note", "1,Sword,1", "2,Shield,3"));
        Assert.True(wider.ShapeConflict);
    }

    [Fact]
    public void Without_a_base_a_difference_is_a_shape_conflict_and_equality_is_in_sync()
    {
        GridMergeResult different = GridMerge.Merge(null, G("Id,Name,Level", "1,Axe,1"), G("Id,Name,Level", "1,Sword,1"));
        Assert.True(different.ShapeConflict);
        Assert.True(different.HasConflict);

        GridMergeResult same = GridMerge.Merge(null, Origin, G("Id,Name,Level", "1,Sword,1", "2,Shield,3"));
        Assert.False(same.HasConflict);
        Assert.False(same.LocalAhead);
        Assert.False(same.RemoteAhead);
    }

    [Fact]
    public void Trailing_empty_cells_and_rows_do_not_count()
    {
        string[][] padded = [["Id", "Name", "Level", "", ""], ["1", "Sword", "1", ""], ["2", "Shield", "3"], [], [""], ["", ""]];
        Assert.True(GridMerge.AreEqual(Origin, padded));
        Assert.False(GridMerge.Merge(Origin, padded, Origin).LocalAhead);

        GridMergeResult merged = GridMerge.Merge(Origin, [["Id", "Name", "Level", ""], ["1", "Axe", "1"], ["2", "Shield", "3"], []], [["Id", "Name", "Level"], ["1", "Sword", "1"], ["2", "Shield", "9", ""]]);
        Assert.False(merged.ShapeConflict);
        Assert.True(GridMerge.AreEqual(G("Id,Name,Level", "1,Axe,1", "2,Shield,9"), merged.Merged));
    }

    [Fact]
    public void Empty_rows_inside_the_grid_still_count()
    {
        Assert.False(GridMerge.AreEqual(G("Id", "", "1"), G("Id", "1")));
        Assert.True(GridMerge.AreEqual(G("Id", "", "1"), G("Id", "", "1", "", "")));
    }

    [Fact]
    public void Differences_list_every_cell_in_reading_order_with_its_address()
    {
        IReadOnlyList<CellDifference> differences = GridMerge.Differences(G("a,b", "c,d"), G("a,x", "c,d", "e"));
        Assert.Equal(["B1", "A3"], differences.Select(difference => difference.A1));
        Assert.Equal(("b", "x"), (differences[0].Left, differences[0].Right));
        Assert.Equal(("", "e"), (differences[1].Left, differences[1].Right));
    }
}
