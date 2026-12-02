# Ledger

The Ledger lists every tracked value of the game, one row per unit or depot and one column per property. In Riverland the columns are Ammo, Fuel and Readiness for units, and Stores and Weather for the depots and Global. Open it with **View > Ledger** (Ctrl+L). It needs a rules pack.

![The Ledger with counters shown, grouped by map](images/ledger.png)

## Toolbar

| Control | What it does |
|---|---|
| **Filter:** | Shows only rows whose name or kind contains the text |
| **Side:** | "All sides", or one side's units, for example "Northern League" |
| **Group by:** | Map (the default), Side or None. Groups get bold header rows |
| **Show counters** | Shows each unit's counter beside its name |
| **Edit tabs…** | Adds, removes or changes your own tabs (below) |
| **Export CSV…** | Saves the current tab's rows and columns as a CSV file |
| **Show units without values** | Also lists units that have no ledger values |
| **Refresh** | Reloads the list |

## Tabs

| Tab | Shows |
|---|---|
| Units | Every unit, with the number of rows in brackets, for example "Units (14)" |
| Depots & Global | The depots and the built-in Global holder |
| Everything | Both together |
| ★ your own tabs | Tabs you made with Edit tabs… |
| **+** | Adds a new tab of your own |

![The Ledger with two tabs of the player's own, Supply and Fuel check](images/ledger-tabs.png)

## Working with the rows

- Click a column header to sort by it. Rows stay under their group header.
- Hover a value to see its breakdown: how it got to where it is, change by change.
- Type in a value cell to change it by hand. Quartermaster asks why ("Manual change"); the reason is required and is kept with the change. You cannot change a value that belongs to a side you do not hold.
- A [computed property](Formula-Reference#computed-properties) cannot be changed by hand: its tooltip shows `= {expression}`, and a cell whose expression fails shows `error` with the message in its tooltip.
- A property with [labels](Making-a-Rules-Pack#labels-for-numbers) shows the label next to the number, for example `3 (Fog)` for a Weather of 3. The value is still the number: typing in the cell starts from `3`, the CSV export holds `3`, and a value with no row in the labels table shows only the number. The breakdown title shows the label too.
- A holder that does not keep a property ([Properties some holders keep](Making-a-Rules-Pack#properties-some-holders-keep)) shows a blank, read-only cell for it, even if an old value is stored. Typing in it is refused with `{holder} does not keep {property}`, for example "South Depot does not keep Ferry tolls". On the **Depots & Global** tab and on your own tabs, such a column is left out when none of the rows shown keeps it.
- With **Show counters** on, hover a counter picture to see it large, and double-click it to find the counter on the map.

![The large counter preview over NL 1 Rifles](images/ledger-tabs-preview.png)

## Places and keyed values

### Places tab

When the pack has a place property (a property **Keyed by** `Hex (place)`), a **Places** tab follows **Everything**. Its first column is **Hex**; the other columns are the place properties, one row per hex that has a stored value. Rows are ordered by hex name and the filter box matches the hex name. A value is edited like any other cell (a note is asked for); a label table shows `3 (Flooded)` next to the number. CSV export works as on the other tabs. A Private place property shows only in a full view (see [Places and keyed values](Making-a-Rules-Pack#places-and-keyed-values)), and a guest's edits are checked by the host: a guest who edits a value hidden from them (a Private place, or a keyed value of a side they do not hold) is refused with `That value belongs to a side you don't hold.`

To give a hex that has no values yet a row, type its name in the **Hex name** box and press **Add place** (tooltip: `Add a row for a hex that has no place values yet.`). A name no board has is refused with `No hex named "0999" on any board.` When there is nothing to show the tab says `No place values yet. A formula output keyed by hex() writes one, or add a hex here.`

### Keyed values

A keyed property has no single value, so the main grid, the CSV and your own tabs leave its column out. Select a row and a panel under the grid, `Keyed values of {row name}`, lists its keyed values with the columns **Property**, **Key** and **Value**: every row of the table for a table-keyed property (an unwritten row shows the Default), and every stored turn plus the current turn for a turn-keyed one; for a property keyed by two parts, every pair of the two (at most 400 pairs, plus every stored pair), with the key shown as `3, Keelboat` (a key typed this way may hold a row key with a comma: it is read at the one comma that gives two valid parts, and refused with `the key "..." can be split more than one way` when two commas would) and the history line `BargesPlanned[3, Keelboat] 0 -> 2`. The panel is hidden for a row with none. Value is editable; a manual change needs a note, and the history line reads `HullCount[Barge] 4 -> 5`. Place values are not listed here; they have their [tab](#places-tab).

## Show in Ledger

To find a counter's row, select the counter on the map and press **Ctrl+L**, or right-click it and choose **Show in Ledger**. The Ledger opens (or comes to the front) with the row selected. With several counters selected, all their rows are selected and the list scrolls to the first one.

- If the row is not on the current tab, or the **Side:** choice hides it, the Ledger moves to the first tab that shows it.
- If the **Filter:** text hides it, the Ledger moves to **Everything** and clears the filter.
- A counter with no ledger values has no row while **Show units without values** is off; the status bar says so.
- You only get rows you may see: a counter of a side hidden from you is never shown.

With nothing selected, Ctrl+L just opens the Ledger.

## Your own tabs

**Edit tabs…** (or the **+** tab) opens the **Edit Ledger tabs** dialog. Your tabs are kept on this computer for this module. They are never saved in the rules pack, a saved game or a turn file.

![The Edit Ledger tabs dialog](images/ledger-tabs-dialog.png)

| Control | What it does |
|---|---|
| Tab list | Your tabs, in order |
| **Add**, **Remove**, **Move up**, **Move down** | Change the list |
| **Name:** | The tab's name |
| **Unit filter:** | Which units the tab shows, written like a formula. Empty means all units. Example: `Fuel < 5`. A filter that does not parse shows the error in red, as in the picture |
| **Columns:** | Tick the properties to show. None ticked means the same columns as the Units tab. **Up** and **Down** change their order |
| **Include depots & Global** | Also lists the depots and Global |
| **Notes:** | Your own notes about the tab |
| **OK**, **Cancel** | OK is greyed out while any tab has a problem; the line at the bottom says which |

A tab whose filter does not parse shows no rows, and a red line at the top of the Ledger says why.
