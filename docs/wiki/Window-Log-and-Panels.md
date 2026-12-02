# Log and side panels

Four panels sit around the map in the main window: the log underneath, the outliner and the phase panel on the right, and in game master mode the counter palette. The phase panel has [its own page](Window-Phases#phase-panel). Each panel has a **Pop out** button that moves it into a window of its own; the button then reads **Dock** and puts it back.

## Log

The log lists everything that happens in the game: moves, dice, formulas, ledger changes, notes, turns and phases. Show or hide it with **View > Log** (Ctrl+Shift+L).

![The log after a few rolls, a turn change and a move](images/log.png)

| Control | What it does |
|---|---|
| Kind buttons (dice, move, place, delete, formula, ledger, note, turn, Calculations, chat) | Show or hide that kind of row. All are on at first |
| **Search:** | Shows only rows that contain the text |
| **Copy** | Copies the selected rows, or every shown row when none is selected |
| **Export log…** | Saves the shown rows as a text or HTML file |
| **Pop out** | Moves the log into its own window |

The columns are Time, Kind, Turn · Phase and Text. Double-click a row about a counter, for example "NL 1 Rifles moved 0202 → 0302", to find that counter on the map.

The time format, and whether move, place and delete rows are shown at all, are set in [Settings](Window-Settings#dice-and-log), on the Dice & Log tab.

In hot-seat and online games each player sees only what their own sides may see. A hidden roll shows as a line such as "Southern Compact rolled dice", without the numbers. A roll is hidden when the formula that rolled it has **Private rolls** ticked. Such a formula's dice that an **Only when** condition skipped are logged too, as `{formula}: {roll}: not rolled` for the players who see the roll, and as the same "Southern Compact rolled dice" line for everyone else, so the other side cannot tell from the log which way the condition fell. A hidden roll shows neither its numbers nor how many dice were rolled, nor how many sides they have.

A checklist line (`Done: ...`) and an acknowledged warning belong to the side whose phase it is: only a player holding that side or an ally of it sees them, and the item text is shown as that player read it (a link to another side's item stays as written). Older lines in a saved game keep the text they were saved with. A reveal line such as `SC 3 Barge: Strength between 4 and 6` is public to everyone who can see the counter; a line about a counter you cannot see is not shown. A sealed answer shows as `{Side} has answered {formula} (sealed)` and nothing more until every side has answered. When the game is over, every player sees every line.

### Chat

In an online game a chat box appears under the log ("Chat — press Enter to send"). Type a message and press Enter or **Send**. Chat lines appear in the log as the chat kind.

## Outliner

The outliner lists the pieces on every map and organisation display with their ledger values. Show or hide it with **View > Outliner**.

| Part | What it shows |
|---|---|
| **Group:** | "By map / org display" or "By side" |
| **Now** | The decisions waiting in the current phase, with their number ("Now — 4"). Double-click one to go to it. Hidden when the rules pack has no phases |
| Tree list | Folders, groups and pieces. The columns are Name, Units, then one column per property that the rules pack shows in the outliner, and alert icons |
| **Pop out** | Moves the outliner into its own window |

- Click **+** or **−** beside a group, or press Right and Left, to open or close it.
- Double-click a piece (or press Enter) to find it on the map. Double-click an organisation display's group to open it.
- Group rows add up their pieces. In Riverland, Fuel and Ammo are totals and Readiness is an average. Hover a number to see the pieces behind it, and hover a column header for what it shows.

There is no screenshot of the outliner yet.

## Counter palette

The counter palette shows every counter the module offers, so a game master can place new ones. It is only available in **game master mode**: tick **Game master mode (shows the counter palette)** in [Settings](Window-Settings#general), on the General tab. Then **View > Counter palette** or the toolbar's **Palette** button shows it.

![The counter palette with the Northern League list open](images/palette.png)

| Part | What it does |
|---|---|
| **Search:** | Searches the counters by name |
| Tree | The module's palette lists. In Riverland: Northern League, Southern Compact and Markers |
| Counter list | The counters of the selected list. Drag one onto a map to place it |
| **Pop out** | Moves the palette into its own window |

In game master mode the counter menu on the map also has **Delete counter**.
