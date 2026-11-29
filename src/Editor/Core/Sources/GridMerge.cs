#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HolySheet.Core.Sources
{
    public sealed record CellConflict(int Row, int Column, string Base, string Local, string Remote)
    {
        public string A1 => CellOrigin.ColumnName(Column) + (Row + 1).ToString(CultureInfo.InvariantCulture);
    }

    public sealed record CellDifference(int Row, int Column, string Left, string Right)
    {
        public string A1 => CellOrigin.ColumnName(Column) + (Row + 1).ToString(CultureInfo.InvariantCulture);
    }

    public sealed class GridMergeResult
    {
        internal GridMergeResult(string[][] merged, IReadOnlyList<CellConflict> conflicts, bool shapeConflict, bool localAhead, bool remoteAhead)
        {
            Merged = merged;
            Conflicts = conflicts;
            ShapeConflict = shapeConflict;
            LocalAhead = localAhead;
            RemoteAhead = remoteAhead;
        }

        public string[][] Merged { get; }

        public IReadOnlyList<CellConflict> Conflicts { get; }

        public bool ShapeConflict { get; }

        public bool LocalAhead { get; }

        public bool RemoteAhead { get; }

        public bool HasConflict => ShapeConflict || Conflicts.Count > 0;
    }

    public static class GridMerge
    {
        public static GridMergeResult Merge(string[][]? baseGrid, string[][] local, string[][] remote)
        {
            string[][] localGrid = Normalize(local);
            string[][] remoteGrid = Normalize(remote);
            var none = Array.Empty<CellConflict>();
            if (AreEqual(localGrid, remoteGrid))
            {
                return new GridMergeResult(localGrid, none, false, false, false);
            }

            if (baseGrid == null)
            {
                return Finish(localGrid, none, true, localGrid, remoteGrid);
            }

            string[][] origin = Normalize(baseGrid);
            bool localChanged = !AreEqual(localGrid, origin);
            bool remoteChanged = !AreEqual(remoteGrid, origin);
            if (!localChanged)
            {
                return Finish(remoteGrid, none, false, localGrid, remoteGrid);
            }

            if (!remoteChanged)
            {
                return Finish(localGrid, none, false, localGrid, remoteGrid);
            }

            if (Rows(origin) != Rows(localGrid) || Rows(origin) != Rows(remoteGrid) || Width(origin) != Width(localGrid) || Width(origin) != Width(remoteGrid))
            {
                return Finish(localGrid, none, true, localGrid, remoteGrid);
            }

            int width = Width(origin);
            var merged = new string[origin.Length][];
            var conflicts = new List<CellConflict>();
            for (int row = 0; row < origin.Length; row++)
            {
                merged[row] = new string[width];
                for (int column = 0; column < width; column++)
                {
                    string baseValue = Cell(origin, row, column);
                    string localValue = Cell(localGrid, row, column);
                    string remoteValue = Cell(remoteGrid, row, column);
                    if (localValue == remoteValue || remoteValue == baseValue)
                    {
                        merged[row][column] = localValue;
                    }
                    else if (localValue == baseValue)
                    {
                        merged[row][column] = remoteValue;
                    }
                    else
                    {
                        merged[row][column] = localValue;
                        conflicts.Add(new CellConflict(row, column, baseValue, localValue, remoteValue));
                    }
                }
            }

            return Finish(Normalize(merged), conflicts, false, localGrid, remoteGrid);
        }

        public static string[][] Normalize(string[][] grid)
        {
            int rows = grid.Length;
            var result = new string[rows][];
            for (int row = 0; row < rows; row++)
            {
                string?[] source = grid[row] ?? Array.Empty<string>();
                int length = source.Length;
                while (length > 0 && string.IsNullOrEmpty(source[length - 1]))
                {
                    length--;
                }

                var cells = new string[length];
                for (int column = 0; column < length; column++)
                {
                    cells[column] = source[column] ?? "";
                }

                result[row] = cells;
            }

            while (rows > 0 && result[rows - 1].Length == 0)
            {
                rows--;
            }

            return rows == result.Length ? result : result.Take(rows).ToArray();
        }

        public static bool AreEqual(string[][] left, string[][] right)
        {
            string[][] a = Normalize(left);
            string[][] b = Normalize(right);
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int row = 0; row < a.Length; row++)
            {
                if (!a[row].AsSpan().SequenceEqual(b[row]))
                {
                    return false;
                }
            }

            return true;
        }

        public static IReadOnlyList<CellDifference> Differences(string[][] left, string[][] right)
        {
            string[][] a = Normalize(left);
            string[][] b = Normalize(right);
            var result = new List<CellDifference>();
            int rows = Math.Max(a.Length, b.Length);
            int width = Math.Max(Width(a), Width(b));
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    string x = Cell(a, row, column);
                    string y = Cell(b, row, column);
                    if (x != y)
                    {
                        result.Add(new CellDifference(row, column, x, y));
                    }
                }
            }

            return result;
        }

        private static GridMergeResult Finish(string[][] merged, IReadOnlyList<CellConflict> conflicts, bool shapeConflict, string[][] local, string[][] remote) =>
            new GridMergeResult(merged, conflicts, shapeConflict, !AreEqual(merged, remote), !AreEqual(merged, local));

        private static int Rows(string[][] grid) => grid.Length;

        private static int Width(string[][] grid) => grid.Length == 0 ? 0 : grid.Max(row => row.Length);

        private static string Cell(string[][] grid, int row, int column) =>
            row < grid.Length && column < grid[row].Length ? grid[row][column] : "";
    }
}
