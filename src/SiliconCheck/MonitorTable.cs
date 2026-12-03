using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SiliconCheck;

internal sealed class TableRow
{
    public TableRow(string key, Device device, params string[] cells)
    { Key = key; Device = device; Cells = cells; }

    public string Key { get; }
    public Device Device { get; }
    public string[] Cells { get; }
    public Reading? Temperature { get; set; }
    public Dictionary<int, double> Numbers { get; } = new();
    public Dictionary<int, ReadingIndicator> Indicators { get; } = new();
}

internal sealed class MonitorTable : DataGridView
{
    public MonitorTable(params (string Title, int Fill)[] columns)
    {
        Dock = DockStyle.Fill;
        BorderStyle = BorderStyle.Fixed3D;
        ReadOnly = true;
        MultiSelect = false;
        AllowUserToAddRows = false;
        AllowUserToDeleteRows = false;
        AllowUserToResizeRows = false;
        AllowUserToOrderColumns = true;
        RowHeadersVisible = false;
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        BackgroundColor = Color.White;
        GridColor = Color.FromArgb(222, 227, 231);
        EnableHeadersVisualStyles = false;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(226, 232, 236);
        ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(21, 38, 56);
        DefaultCellStyle.ForeColor = Color.FromArgb(19, 36, 54);
        DefaultCellStyle.SelectionBackColor = Color.FromArgb(13, 64, 106);
        DefaultCellStyle.SelectionForeColor = Color.White;
        AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(246, 248, 249);
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        RowTemplate.Height = 24;
        ColumnHeadersHeight = 27;
        DoubleBuffered = true;

        for (int index = 0; index < columns.Length; index++)
        {
            var (title, fill) = columns[index];
            Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "column" + index,
                HeaderText = title,
                SortMode = DataGridViewColumnSortMode.Automatic,
                MinimumWidth = 49,
                FillWeight = fill
            });
        }

        SortCompare += CompareNumbers;
        DpiChangedAfterParent += (_, _) => ResizeRowsToText();
        FontChanged += (_, _) => ResizeRowsToText();
        ResizeRowsToText();
    }

    public TableRow? Selected => CurrentRow?.Tag as TableRow;

    private void ResizeRowsToText()
    {
        int rowHeight = Math.Max(LogicalToDeviceUnits(25), Font.Height + LogicalToDeviceUnits(8));
        RowTemplate.Height = rowHeight;
        ColumnHeadersHeight = rowHeight + LogicalToDeviceUnits(3);
        foreach (DataGridViewRow row in Rows) row.Height = rowHeight;
        foreach (DataGridViewColumn column in Columns) column.MinimumWidth = LogicalToDeviceUnits(49);
        FitReadouts(Rows.Cast<DataGridViewRow>().Select(row => row.Tag).OfType<TableRow>());
    }

    private void FitReadouts(IEnumerable<TableRow> readings)
    {
        var status = Columns.Cast<DataGridViewColumn>().FirstOrDefault(column => column.HeaderText == "Status");
        int padding = LogicalToDeviceUnits(14);
        var widths = Columns.Cast<DataGridViewColumn>().Select(column => column.MinimumWidth).ToArray();
        foreach (var reading in readings)
        {
            foreach (int index in reading.Numbers.Keys)
                widths[index] = Math.Max(widths[index], TextRenderer.MeasureText(reading.Cells[index], Font).Width + padding);
            if (status != null)
                widths[status.Index] = Math.Max(widths[status.Index], TextRenderer.MeasureText(reading.Cells[status.Index], Font).Width + padding);
        }
        for (int index = 0; index < widths.Length; index++)
            if (Columns[index].MinimumWidth != widths[index]) Columns[index].MinimumWidth = widths[index];
    }

    public void ShowRows(IEnumerable<TableRow> contents)
    {
        string? selected = Selected?.Key;
        int first = FirstDisplayedScrollingRowIndex;
        var sorting = SortedColumn;
        var order = SortOrder;

        SuspendLayout();
        var bound = contents.ToArray();
        Rows.Clear();
        FitReadouts(bound);
        foreach (var item in bound)
        {
            int index = Rows.Add(item.Cells);
            var row = Rows[index];
            row.Tag = item;
            if (item.Device.Notices.Any(notice => notice.Level == Level.Warning))
                row.DefaultCellStyle.ForeColor = Color.FromArgb(151, 34, 41);
            else if (item.Device.Notices.Any(notice => notice.Level == Level.Attention))
                row.DefaultCellStyle.ForeColor = Color.FromArgb(122, 73, 4);

            foreach (var indicator in item.Indicators)
            {
                var cell = row.Cells[indicator.Key];
                var colors = ReadingIndicator.Colors(indicator.Value.Tone);
                cell.Style.BackColor = colors.Background;
                cell.Style.ForeColor = colors.Text;
                cell.Style.SelectionBackColor = colors.Background;
                cell.Style.SelectionForeColor = colors.Text;
                cell.ToolTipText = indicator.Value.Hint;
            }
        }

        if (Rows.Count > 0 && sorting != null && order != SortOrder.None)
            Sort(sorting, order == SortOrder.Ascending ? System.ComponentModel.ListSortDirection.Ascending
                : System.ComponentModel.ListSortDirection.Descending);
        if (Rows.Count > 0 && selected != null)
        {
            var row = Rows.Cast<DataGridViewRow>().FirstOrDefault(item => (item.Tag as TableRow)?.Key == selected);
            if (row != null)
                CurrentCell = row.Cells[0];
        }
        if (Rows.Count > 0 && first >= 0 && first < Rows.Count && first != FirstDisplayedScrollingRowIndex)
            FirstDisplayedScrollingRowIndex = first;
        ResumeLayout();
    }

    private void CompareNumbers(object? sender, DataGridViewSortCompareEventArgs e)
    {
        if (Rows[e.RowIndex1].Tag is not TableRow one || Rows[e.RowIndex2].Tag is not TableRow two)
            return;

        int column = e.Column.Index;
        bool hasOne = one.Numbers.TryGetValue(column, out double valueOne);
        bool hasTwo = two.Numbers.TryGetValue(column, out double valueTwo);
        if (!hasOne && !hasTwo) return;
        e.SortResult = hasOne == hasTwo ? valueOne.CompareTo(valueTwo) : hasOne ? -1 : 1;
        e.Handled = true;
    }
}
