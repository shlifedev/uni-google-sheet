#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using HolySheet.Core.Config;
using HolySheet.Core.Csv;

namespace HolySheet.Core.Sources
{
    internal static class SnapshotBases
    {
        public const string RelativeDirectory = LocalProfiles.RelativeDirectory + "/base";

        public static string FolderFor(string baseDirectory, string spreadsheetId)
        {
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(spreadsheetId));
            }

            var hex = new StringBuilder(hash.Length * 2);
            foreach (byte value in hash)
            {
                hex.Append(value.ToString("x2"));
            }

            return Path.GetFullPath(Path.Combine(baseDirectory, RelativeDirectory, hex.ToString()));
        }

        public static string? Read(string baseDirectory, string spreadsheetId, string fileName)
        {
            string path = Path.Combine(FolderFor(baseDirectory, spreadsheetId), fileName);
            return File.Exists(path) ? SourceFiles.ReadAllText(path) : null;
        }

        public static void Write(string baseDirectory, string spreadsheetId, string fileName, string text)
        {
            LocalProfiles.EnsureDirectory(baseDirectory);
            string folder = FolderFor(baseDirectory, spreadsheetId);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, fileName);
            byte[] bytes = new UTF8Encoding(false).GetBytes(text.Replace("\r\n", "\n"));
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            {
                File.WriteAllBytes(path, bytes);
            }
        }

        public static void Delete(string baseDirectory, string spreadsheetId, string fileName)
        {
            string path = Path.Combine(FolderFor(baseDirectory, spreadsheetId), fileName);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    internal static class CellReport
    {
        public const int Limit = 20;

        public static string Quote(string value)
        {
            string text = value.Replace("\r", "").Replace("\n", "\\n");
            return "\"" + (text.Length > 60 ? text.Substring(0, 57) + "..." : text) + "\"";
        }

        public static IEnumerable<string> Lines(IReadOnlyList<CellDifference> differences, string left, string right)
        {
            foreach (CellDifference difference in differences.Take(Limit))
            {
                yield return $"  {difference.A1}: {left} {Quote(difference.Left)}, {right} {Quote(difference.Right)}";
            }

            if (differences.Count > Limit)
            {
                yield return $"  ... and {differences.Count - Limit} more cells";
            }
        }

        public static IEnumerable<string> Lines(IReadOnlyList<CellConflict> conflicts, string left, string right)
        {
            foreach (CellConflict conflict in conflicts.Take(Limit))
            {
                yield return $"  {conflict.A1}: last synced {Quote(conflict.Base)}, {left} {Quote(conflict.Local)}, {right} {Quote(conflict.Remote)}";
            }

            if (conflicts.Count > Limit)
            {
                yield return $"  ... and {conflicts.Count - Limit} more cells";
            }
        }
    }

    internal sealed class SnapshotSync
    {
        public SnapshotSync(string baseDirectory, string spreadsheetId, bool discardLocal)
        {
            BaseDirectory = baseDirectory;
            SpreadsheetId = spreadsheetId;
            DiscardLocal = discardLocal;
        }

        public string BaseDirectory { get; }

        public string SpreadsheetId { get; }

        public bool DiscardLocal { get; }

        public void WriteBase(string fileName, string text) => SnapshotBases.Write(BaseDirectory, SpreadsheetId, fileName, text);

        public void DeleteBase(string fileName) => SnapshotBases.Delete(BaseDirectory, SpreadsheetId, fileName);

        public void Guard(string snapshotDirectory, string workbook, IReadOnlyList<string> names, IReadOnlyList<string> texts)
        {
            if (DiscardLocal)
            {
                return;
            }

            var blocks = new List<string>();
            for (int index = 0; index < names.Count; index++)
            {
                string fileName = GoogleSheetsSource.SafeFileName(names[index]) + ".csv";
                string path = Path.Combine(snapshotDirectory, fileName);
                string? baseText = SnapshotBases.Read(BaseDirectory, SpreadsheetId, fileName);
                if (baseText == null || !File.Exists(path))
                {
                    continue;
                }

                string label = $"{workbook} / {names[index]}";
                string[][] remote;
                string[][] origin;
                try
                {
                    remote = BuiltinCsvParser.Instance.Parse(texts[index]).ToArray();
                    origin = BuiltinCsvParser.Instance.Parse(baseText).ToArray();
                }
                catch (CsvFormatException)
                {
                    continue;
                }

                string[][] local;
                try
                {
                    local = BuiltinCsvParser.Instance.Parse(SourceFiles.ReadAllText(path)).ToArray();
                }
                catch (CsvFormatException exception)
                {
                    blocks.Add($"{label}: the snapshot file {fileName} is not valid CSV: {exception.Message}");
                    continue;
                }

                GridMergeResult merge = GridMerge.Merge(origin, local, remote);
                if (!merge.HasConflict && !merge.LocalAhead)
                {
                    continue;
                }

                IReadOnlyList<CellDifference> differences = GridMerge.Differences(merge.Merged, remote);
                var block = new List<string> { $"{label}: the snapshot file {fileName} holds {differences.Count} cell(s) that Google does not have." };
                block.AddRange(CellReport.Lines(differences, "snapshot", "Google"));
                blocks.Add(string.Join("\n", block));
            }

            if (blocks.Count > 0)
            {
                throw new GoogleSourceException(string.Join("\n", blocks),
                    "Run 'holysheet push' to send the snapshot's changes to Google, or pass --discard-local to build, check or watch to take Google's content and drop them.");
            }
        }
    }
}
