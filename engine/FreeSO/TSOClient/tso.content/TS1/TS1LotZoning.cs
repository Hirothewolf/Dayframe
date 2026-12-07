using System;
using System.Collections.Generic;
using System.Globalization;
using FSO.Files.Formats.IFF.Chunks;

namespace FSO.Content.TS1
{
    internal static class TS1LotZoning
    {
        internal static KeyValuePair<short, short> ReadInternalRow(STR table, int rowIndex)
        {
            if (!TryReadInternalRow(table, rowIndex, out var row))
                throw new FormatException("LotZoning row " + rowIndex + " is not a lot entry.");
            return row;
        }

        internal static bool TryReadInternalRow(STR table, int rowIndex, out KeyValuePair<short, short> row)
        {
            row = default;
            // Lot IDs and zone tokens belong to the canonical data table, not its translations.
            // Display labels are resolved separately by the UI from these numeric zone IDs.
            // FORK-01j: a row that is not "<lot>, <zone>" (blank, header, comment) is not a lot and is skipped.
            var canonicalRow = table.GetString(rowIndex, STRLangCode.EnglishUS)?.Split(',');
            if (canonicalRow == null || canonicalRow.Length < 2) return false;
            if (!short.TryParse(canonicalRow[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var lotId) || lotId <= 0)
                return false;
            var zoneToken = canonicalRow[1];
            var zoneId = (short)(zoneToken == " community" ? 1 : 0);
            row = new KeyValuePair<short, short>(lotId, zoneId);
            return true;
        }
    }
}
