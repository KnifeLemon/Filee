# Shelf

The Shelf is a small floating panel for moving files between places that aren't open at the same time: collect
pictures from several folders, then drop them all into one chat or upload form; park a download while switching tabs.
It is Filee's take on the "put it aside for a moment" step of a drag gesture (issue #874).

![Shelf with six files](images/issue-874-shelf-files.png)

## Where the actions live

*Add to Shelf* and *Show Shelf* are built-in **actions** in the *Actions* tab of *Settings → Donut toolbar*.
Neither is added to a default donut: drag a chip onto a back face (press <kbd>Tab</kbd> on the open donut to flip
to it) or into a group slice. The two actions work on every file type, including folders.

- **Add to Shelf** parks the files on the donut on the Shelf and shows the panel beside the pointer.
- **Show Shelf** shows the panel wherever it was last left, with or without files. It is also in the tray /
  menu-bar menu and in *Settings → General → Shelf*.

![Actions tab in the toolbar editor](images/issue-874-palette-actions.png)

Actions write no output files and use no conversion engine (see [ENGINES.md](ENGINES.md)). They are not offered in
the Presets editor's target list, watch folders or `filee --preset`.

![Add to Shelf placed on the pictures donut's back face](images/issue-874-placed-action.png)

## The panel

- Each row shows a thumbnail for pictures and videos (when `HistoryThumbnails` can read them, up to 64 MB and
  4096 × 4096 decoded pixels), a file or folder icon otherwise, the file or folder name, and the containing folder's
  name. Hovering a row shows its full path in a tooltip.
- A file that has gone (moved without a bookmark, deleted, or a removed drive) stays as a greyed **Not found** row
  with its own **×** button. It is never dragged out silently and never converted.
- **Click**, <kbd>Ctrl</kbd> / <kbd>⌘</kbd>-click, <kbd>Shift</kbd>-click and <kbd>Ctrl</kbd> / <kbd>⌘</kbd>+<kbd>A</kbd>
  select rows. <kbd>Delete</kbd> removes the selected rows from the Shelf, <kbd>Ctrl</kbd> / <kbd>⌘</kbd>+<kbd>Z</kbd>
  undoes the last add, remove or clear, and <kbd>Enter</kbd> opens the selected files with the system's app.
- **Clear** empties the list and **×** hides the panel. Both leave every file on disk untouched. The panel also
  hides itself when the last row is removed or cleared; *Show Shelf* can open the empty panel again.

![Empty Shelf](images/issue-874-shelf-empty.png)

## Dragging

- **Dragging rows out** starts a normal system file drag (`Copy | Move`), so the destination decides whether to
  copy or move, exactly as from Explorer or Finder. Available rows in the Shelf's order are offered; missing ones
  are left out.
- **Dragging with the gesture modifier held** (the modifier configured in *Settings → Shortcuts* for the donut
  drag gesture, <kbd>Ctrl</kbd> on Windows and Linux, <kbd>Option</kbd> on macOS) opens the donut on the selected
  files instead of starting a system drag.
- **Dropping files onto the panel** adds them. A drag from a browser follows the same rule as everywhere else in
  Filee: the files are saved into the Downloads folder from *Settings → General* first, then their paths go onto
  the Shelf.

## Safe by design

- The Shelf holds **references, not copies**. Nothing is copied when files are added, and **nothing is ever
  deleted from disk**: Clear, Delete, Undo and × change only the list.
- The list lives in `shelf.json` beside `settings.json` in Filee's data directory, written atomically (temp file
  plus replace) on every change. It stores paths, optional bookmarks, ids and the "Not found" flag; at most
  2,000 rows, and at most 20 undo steps.
- Availability is refreshed when the panel opens and every five seconds while it is visible. On macOS a
  CoreFoundation bookmark is created for each item and resolved without UI or mounting, so **moved or renamed
  files are followed**; a file in the Trash counts as gone, as for aliases. On Windows and Linux references are
  paths, so moving or renaming a file marks it "Not found" rather than guessing another file.
- Position, size and the always-on-top setting are saved quietly in `settings.json` (`ShelfWindow`, `ShelfPinned`).
  The panel opens without taking focus, is brought back to the top of the z-order on show, and is pulled back onto
  a visible working area when monitors or DPI scaling change. The bottom-right grip resizes it.

## Platform notes

- **Windows**: topmost frameless window; `RaiseTopmost` puts it back above normal windows when Windows pushes
  topmost windows down. Native file drags are built from `IStorageProvider` file items.
- **Linux**: X11 topmost support via `RaiseTopmost`; on native Wayland a hidden surface is destroyed, so the
  window is recreated on the next show and placement is restored from settings.
- **macOS**: non-activating topmost panel with file drag types registered for Finder and other file managers;
  CoreFoundation bookmarks follow moves and renames and refuse Trash targets.

Icons and thumbnails are only decoded for visible rows, with at most two decodes in flight, using the same cache
as Home's recent conversions.
