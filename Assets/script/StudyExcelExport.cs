using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

// Optional reading copies of the authoritative CSV logs. Widths depend only on the title rows;
// the large body values never affect widths or require loading the whole log into memory.
public static class StudyExcelExport
{
    const int MaximumRows = 1048576;
    const int MaximumColumns = 16384;
    const int MaximumCellCharacters = 32767;
    const int LongValueChunkCharacters = 30000;
    const string SpreadsheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    const string RelationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    const string PackageRelationshipNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";

    // maxBytes >= 0 limits reading to a stable byte snapshot. In that case an unterminated last
    // CSV record is excluded, even if it could be a valid final record in a completed file.
    // titleRows = 2 is suitable for the English/Chinese horizontal header reference.
    public static void WriteCsv(string csvPath, string outputPath = null, int titleRows = 1, long maxBytes = -1)
    {
        if (string.IsNullOrWhiteSpace(csvPath))
            throw new ArgumentException("The CSV path is required.", nameof(csvPath));
        if (titleRows < 1 || titleRows >= MaximumRows)
            throw new ArgumentOutOfRangeException(nameof(titleRows));
        if (maxBytes < -1)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));

        csvPath = Path.GetFullPath(csvPath);
        outputPath = Path.GetFullPath(outputPath ?? Path.ChangeExtension(csvPath, ".xlsx"));
        if (string.Equals(csvPath, outputPath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The Excel copy must not overwrite the CSV.", nameof(outputPath));
        string directory = Path.GetDirectoryName(outputPath);
        Directory.CreateDirectory(directory);
        string token = Guid.NewGuid().ToString("N");
        string temporary = Path.Combine(directory, ".excel-" + token + ".tmp");
        string longValuesPath = Path.Combine(directory, ".excel-long-values-" + token + ".tmp");
        try
        {
            using (var input = new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var snapshot = new LimitedReadStream(input, maxBytes >= 0 ? Math.Min(maxBytes, input.Length) : input.Length))
            // A byte snapshot can end inside the final UTF-8 character. Its unfinished record
            // is discarded below; replacing that final decoder fragment must not abort export.
            using (var reader = new StreamReader(snapshot, new UTF8Encoding(false, maxBytes < 0), true, 65536))
            using (var records = ReadCsv(reader, maxBytes >= 0).GetEnumerator())
            using (var longValues = new FileStream(longValuesPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var longWriter = new BinaryWriter(longValues, new UTF8Encoding(false, true), true))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                var titles = new List<string[]>();
                for (int i = 0; i < titleRows; i++)
                {
                    if (!records.MoveNext())
                        throw new InvalidDataException("The CSV does not contain all title rows.");
                    titles.Add(records.Current);
                }
                int columns = titles[0].Length;
                if (columns == 0 || columns > MaximumColumns)
                    throw new InvalidDataException("The CSV exceeds the Excel column limit.");
                foreach (string[] title in titles)
                    ValidateColumns(title, columns);
                double[] widths = TitleWidths(titles, columns);
                var sheets = new List<string>();
                int longValueId = 0;
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    XmlWriter sheet = null;
                    int row = 0;
                    try
                    {
                        string sheetName = StartDataSheet(archive, sheets, titles, widths, longWriter,
                            ref longValueId, ref sheet, ref row);
                        while (records.MoveNext())
                        {
                            string[] fields = records.Current;
                            ValidateColumns(fields, columns);
                            if (row == MaximumRows)
                            {
                                FinishSheet(sheet);
                                sheet = null;
                                sheetName = StartDataSheet(archive, sheets, titles, widths, longWriter,
                                    ref longValueId, ref sheet, ref row);
                            }
                            WriteRow(sheet, fields, ++row, false, sheetName, longWriter, ref longValueId);
                        }
                        FinishSheet(sheet);
                        sheet = null;
                    }
                    finally
                    {
                        if (sheet != null)
                            sheet.Dispose();
                    }

                    longWriter.Flush();
                    if (longValueId > 0)
                    {
                        longValues.Position = 0;
                        WriteLongValueSheets(archive, sheets, longValues);
                    }
                    WritePackage(archive, sheets);
                }
                output.Flush(true);
            }
            if (File.Exists(outputPath))
                File.Replace(temporary, outputPath, null);
            else
                File.Move(temporary, outputPath);
        }
        finally
        {
            DeleteTemporary(temporary);
            DeleteTemporary(longValuesPath);
        }
    }

    static string StartDataSheet(ZipArchive archive, List<string> sheets, List<string[]> titles,
        double[] widths, BinaryWriter longWriter, ref int longValueId, ref XmlWriter writer, ref int row)
    {
        string name = sheets.Count == 0 ? "Data" : "Data " + (sheets.Count + 1).ToString(CultureInfo.InvariantCulture);
        writer = StartSheet(archive, sheets, name, widths, titles.Count);
        row = 0;
        foreach (string[] title in titles)
            WriteRow(writer, title, ++row, true, name, longWriter, ref longValueId);
        return name;
    }

    static void ValidateColumns(string[] fields, int columns)
    {
        if (fields.Length != columns)
            throw new InvalidDataException("A CSV row has a different number of columns from its titles.");
    }

    static double[] TitleWidths(List<string[]> titles, int columns)
    {
        var result = new double[columns];
        for (int column = 0; column < columns; column++)
        {
            int length = 0;
            foreach (string[] title in titles)
                length = Math.Max(length, DisplayWidth(title[column]));
            result[column] = Math.Min(255d, Math.Max(10d, length + 4d));
        }
        return result;
    }

    static int DisplayWidth(string value)
    {
        int line = 0, longest = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\r' || c == '\n')
            {
                longest = Math.Max(longest, line);
                line = 0;
                continue;
            }
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(value, i);
            if (category == UnicodeCategory.NonSpacingMark || category == UnicodeCategory.EnclosingMark ||
                category == UnicodeCategory.Format)
                continue;
            int code = char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])
                ? char.ConvertToUtf32(c, value[++i]) : c;
            bool wide = code >= 0x1100 && (code <= 0x115f || code == 0x2329 || code == 0x232a ||
                code >= 0x2e80 && code <= 0xa4cf || code >= 0xac00 && code <= 0xd7a3 ||
                code >= 0xf900 && code <= 0xfaff || code >= 0xfe10 && code <= 0xfe6f ||
                code >= 0xff01 && code <= 0xff60 || code >= 0xffe0 && code <= 0xffe6 || code >= 0x1f000);
            line += wide ? 2 : c == '\t' ? 4 : 1;
        }
        return Math.Max(longest, line);
    }

    static XmlWriter StartSheet(ZipArchive archive, List<string> sheets, string name, double[] widths, int titleRows)
    {
        sheets.Add(name);
        XmlWriter writer = EntryWriter(archive, "xl/worksheets/sheet" + sheets.Count.ToString(CultureInfo.InvariantCulture) + ".xml");
        writer.WriteStartDocument();
        writer.WriteStartElement("worksheet", SpreadsheetNamespace);
        writer.WriteStartElement("sheetViews");
        writer.WriteStartElement("sheetView");
        writer.WriteAttributeString("workbookViewId", "0");
        writer.WriteStartElement("pane");
        writer.WriteAttributeString("ySplit", titleRows.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("topLeftCell", "A" + (titleRows + 1).ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("activePane", "bottomLeft");
        writer.WriteAttributeString("state", "frozen");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("sheetFormatPr");
        writer.WriteAttributeString("defaultRowHeight", "15");
        writer.WriteEndElement();
        writer.WriteStartElement("cols");
        for (int i = 0; i < widths.Length; i++)
        {
            string index = (i + 1).ToString(CultureInfo.InvariantCulture);
            writer.WriteStartElement("col");
            writer.WriteAttributeString("min", index);
            writer.WriteAttributeString("max", index);
            writer.WriteAttributeString("width", widths[i].ToString("0.##", CultureInfo.InvariantCulture));
            writer.WriteAttributeString("customWidth", "1");
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
        writer.WriteStartElement("sheetData");
        return writer;
    }

    static void FinishSheet(XmlWriter writer)
    {
        writer.WriteEndElement(); // sheetData
        writer.WriteEndElement(); // worksheet
        writer.WriteEndDocument();
        writer.Dispose();
    }

    static void WriteRow(XmlWriter writer, string[] fields, int row, bool title, string sheetName,
        BinaryWriter longWriter, ref int longValueId)
    {
        writer.WriteStartElement("row");
        writer.WriteAttributeString("r", row.ToString(CultureInfo.InvariantCulture));
        if (title)
        {
            writer.WriteAttributeString("ht", "20");
            writer.WriteAttributeString("customHeight", "1");
        }
        for (int column = 0; column < fields.Length; column++)
        {
            string value = fields[column] ?? string.Empty;
            string columnName = ColumnName(column);
            if (value.Length > MaximumCellCharacters)
            {
                string id = "L" + (++longValueId).ToString(CultureInfo.InvariantCulture);
                List<string> chunks = SplitLongValue(value);
                for (int i = 0; i < chunks.Count; i++)
                {
                    longWriter.Write(id);
                    longWriter.Write(sheetName);
                    longWriter.Write(row);
                    longWriter.Write(columnName);
                    longWriter.Write(i + 1);
                    longWriter.Write(chunks.Count);
                    longWriter.Write(chunks[i]);
                }
                value = "[Long value " + id + ": " + chunks.Count.ToString(CultureInfo.InvariantCulture) +
                    " parts in LongValues sheets; original CSV preserved]";
            }
            WriteCell(writer, columnName + row.ToString(CultureInfo.InvariantCulture), value, title);
        }
        writer.WriteEndElement();
    }

    static List<string> SplitLongValue(string value)
    {
        var chunks = new List<string>();
        for (int start = 0; start < value.Length;)
        {
            int length = Math.Min(LongValueChunkCharacters, value.Length - start);
            if (start + length < value.Length && char.IsHighSurrogate(value[start + length - 1]) &&
                char.IsLowSurrogate(value[start + length]))
                length--;
            chunks.Add(value.Substring(start, length));
            start += length;
        }
        return chunks;
    }

    static void WriteLongValueSheets(ZipArchive archive, List<string> sheets, Stream source)
    {
        string[] header = { "value_id", "source_sheet", "source_row", "source_column", "part", "parts", "value" };
        double[] widths = TitleWidths(new List<string[]> { header }, header.Length);
        using (var reader = new BinaryReader(source, new UTF8Encoding(false, true), true))
        {
            XmlWriter writer = null;
            int row = MaximumRows, partSheet = 0, unusedId = 0;
            try
            {
                while (source.Position < source.Length)
                {
                    if (row == MaximumRows)
                    {
                        if (writer != null)
                        {
                            FinishSheet(writer);
                            writer = null;
                        }
                        string name = ++partSheet == 1 ? "LongValues" : "LongValues " + partSheet.ToString(CultureInfo.InvariantCulture);
                        writer = StartSheet(archive, sheets, name, widths, 1);
                        row = 0;
                        WriteRow(writer, header, ++row, true, name, null, ref unusedId);
                    }
                    string[] fields =
                    {
                        reader.ReadString(), reader.ReadString(), reader.ReadInt32().ToString(CultureInfo.InvariantCulture),
                        reader.ReadString(), reader.ReadInt32().ToString(CultureInfo.InvariantCulture),
                        reader.ReadInt32().ToString(CultureInfo.InvariantCulture), reader.ReadString()
                    };
                    WriteRow(writer, fields, ++row, false, string.Empty, null, ref unusedId);
                }
                if (writer != null)
                {
                    FinishSheet(writer);
                    writer = null;
                }
            }
            finally
            {
                if (writer != null)
                    writer.Dispose();
            }
        }
    }

    static void WriteCell(XmlWriter writer, string address, string value, bool title)
    {
        writer.WriteStartElement("c");
        writer.WriteAttributeString("r", address);
        writer.WriteAttributeString("t", "inlineStr");
        if (title)
            writer.WriteAttributeString("s", "1");
        writer.WriteStartElement("is");
        writer.WriteStartElement("t");
        writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
        writer.WriteString(ExcelString(value));
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    // SpreadsheetML escapes XML-incompatible UTF-16 characters as _xHHHH_. Literal sequences
    // with this spelling must escape their underscore too, so values round-trip without loss.
    static string ExcelString(string value)
    {
        StringBuilder escaped = null;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            bool literalEscape = c == '_' && i + 6 < value.Length &&
                (value[i + 1] == 'x' || value[i + 1] == 'X') && value[i + 6] == '_' &&
                IsHex(value[i + 2]) && IsHex(value[i + 3]) && IsHex(value[i + 4]) && IsHex(value[i + 5]);
            bool invalid = c < 0x20 && c != '\t' && c != '\n' && c != '\r' || c == 0xfffe || c == 0xffff ||
                char.IsHighSurrogate(c) && (i + 1 == value.Length || !char.IsLowSurrogate(value[i + 1])) ||
                char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(value[i - 1]));
            if (literalEscape || invalid)
            {
                if (escaped == null)
                    escaped = new StringBuilder(value.Length + 16).Append(value, 0, i);
                escaped.Append("_x").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('_');
            }
            else if (escaped != null)
                escaped.Append(c);
        }
        return escaped == null ? value : escaped.ToString();
    }

    static bool IsHex(char c) => c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F';

    static string ColumnName(int index)
    {
        string result = string.Empty;
        do
        {
            result = (char)('A' + index % 26) + result;
            index = index / 26 - 1;
        } while (index >= 0);
        return result;
    }

    static XmlWriter EntryWriter(ZipArchive archive, string name)
    {
        return XmlWriter.Create(archive.CreateEntry(name, CompressionLevel.Fastest).Open(), new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false), CloseOutput = true, Indent = false,
            NewLineHandling = NewLineHandling.Entitize
        });
    }

    static void WritePackage(ZipArchive archive, List<string> sheets)
    {
        using (XmlWriter writer = EntryWriter(archive, "[Content_Types].xml"))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
            Element(writer, "Default", "Extension", "rels", "ContentType", "application/vnd.openxmlformats-package.relationships+xml");
            Element(writer, "Default", "Extension", "xml", "ContentType", "application/xml");
            Element(writer, "Override", "PartName", "/xl/workbook.xml", "ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
            Element(writer, "Override", "PartName", "/xl/styles.xml", "ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
            for (int i = 0; i < sheets.Count; i++)
                Element(writer, "Override", "PartName", "/xl/worksheets/sheet" + (i + 1).ToString(CultureInfo.InvariantCulture) + ".xml",
                    "ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
        using (XmlWriter writer = EntryWriter(archive, "_rels/.rels"))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("Relationships", PackageRelationshipNamespace);
            Element(writer, "Relationship", "Id", "rId1", "Type", RelationshipNamespace + "/officeDocument", "Target", "xl/workbook.xml");
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
        using (XmlWriter writer = EntryWriter(archive, "xl/workbook.xml"))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("workbook", SpreadsheetNamespace);
            writer.WriteAttributeString("xmlns", "r", null, RelationshipNamespace);
            writer.WriteStartElement("bookViews");
            Element(writer, "workbookView");
            writer.WriteEndElement();
            writer.WriteStartElement("sheets");
            for (int i = 0; i < sheets.Count; i++)
            {
                string id = (i + 1).ToString(CultureInfo.InvariantCulture);
                writer.WriteStartElement("sheet");
                writer.WriteAttributeString("name", sheets[i]);
                writer.WriteAttributeString("sheetId", id);
                writer.WriteAttributeString("r", "id", RelationshipNamespace, "rId" + id);
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
        using (XmlWriter writer = EntryWriter(archive, "xl/_rels/workbook.xml.rels"))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("Relationships", PackageRelationshipNamespace);
            for (int i = 0; i < sheets.Count; i++)
            {
                string id = (i + 1).ToString(CultureInfo.InvariantCulture);
                Element(writer, "Relationship", "Id", "rId" + id, "Type", RelationshipNamespace + "/worksheet", "Target", "worksheets/sheet" + id + ".xml");
            }
            Element(writer, "Relationship", "Id", "rIdStyles", "Type", RelationshipNamespace + "/styles", "Target", "styles.xml");
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
        using (XmlWriter writer = EntryWriter(archive, "xl/styles.xml"))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("styleSheet", SpreadsheetNamespace);
            writer.WriteStartElement("fonts"); writer.WriteAttributeString("count", "2");
            for (int i = 0; i < 2; i++)
            {
                writer.WriteStartElement("font");
                Element(writer, "sz", "val", "11"); Element(writer, "name", "val", "Calibri");
                if (i == 1) Element(writer, "b");
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            writer.WriteStartElement("fills"); writer.WriteAttributeString("count", "2");
            writer.WriteStartElement("fill"); Element(writer, "patternFill", "patternType", "none"); writer.WriteEndElement();
            writer.WriteStartElement("fill"); Element(writer, "patternFill", "patternType", "gray125"); writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteStartElement("borders"); writer.WriteAttributeString("count", "1");
            writer.WriteStartElement("border");
            foreach (string edge in new[] { "left", "right", "top", "bottom", "diagonal" }) Element(writer, edge);
            writer.WriteEndElement(); writer.WriteEndElement();
            writer.WriteStartElement("cellStyleXfs"); writer.WriteAttributeString("count", "1");
            Element(writer, "xf", "numFmtId", "0", "fontId", "0", "fillId", "0", "borderId", "0");
            writer.WriteEndElement();
            writer.WriteStartElement("cellXfs"); writer.WriteAttributeString("count", "2");
            Element(writer, "xf", "numFmtId", "0", "fontId", "0", "fillId", "0", "borderId", "0", "xfId", "0");
            Element(writer, "xf", "numFmtId", "0", "fontId", "1", "fillId", "0", "borderId", "0", "xfId", "0", "applyFont", "1");
            writer.WriteEndElement();
            writer.WriteStartElement("cellStyles"); writer.WriteAttributeString("count", "1");
            Element(writer, "cellStyle", "name", "Normal", "xfId", "0", "builtinId", "0");
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
    }

    static void Element(XmlWriter writer, string name, params string[] attributes)
    {
        writer.WriteStartElement(name);
        for (int i = 0; i < attributes.Length; i += 2)
            writer.WriteAttributeString(attributes[i], attributes[i + 1]);
        writer.WriteEndElement();
    }

    static IEnumerable<string[]> ReadCsv(TextReader reader, bool terminatedRecordsOnly)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, closedQuote = false, started = false;
        long record = 1;
        int next;
        while ((next = reader.Read()) != -1)
        {
            char c = (char)next;
            if (quoted)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"') { reader.Read(); field.Append('"'); }
                    else { quoted = false; closedQuote = true; }
                }
                else field.Append(c);
                continue;
            }
            if (c == ',')
            {
                fields.Add(field.ToString()); field.Clear(); closedQuote = false; started = true;
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && reader.Peek() == '\n') reader.Read();
                if (started || fields.Count > 0 || field.Length > 0)
                {
                    fields.Add(field.ToString());
                    yield return fields.ToArray();
                    record++;
                }
                fields.Clear(); field.Clear(); closedQuote = false; started = false;
            }
            else if (c == '"' && field.Length == 0 && !closedQuote)
            {
                quoted = true; started = true;
            }
            else
            {
                if (closedQuote || c == '"')
                    throw new InvalidDataException("Invalid quote in CSV record " + record.ToString(CultureInfo.InvariantCulture));
                field.Append(c); started = true;
            }
        }
        if (terminatedRecordsOnly)
            yield break;
        if (quoted)
            throw new InvalidDataException("Unterminated quoted CSV field.");
        if (started || fields.Count > 0 || field.Length > 0)
        {
            fields.Add(field.ToString());
            yield return fields.ToArray();
        }
    }

    static void DeleteTemporary(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    sealed class LimitedReadStream : Stream
    {
        readonly Stream inner;
        readonly long length;
        long position;
        public LimitedReadStream(Stream inner, long length) { this.inner = inner; this.length = length; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int amount = (int)Math.Min(count, length - position);
            if (amount <= 0) return 0;
            int read = inner.Read(buffer, offset, amount);
            position += read;
            return read;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
