# The logo and the icons

Verto's logo is the letter **V** drawn as an orange (`#FF4D00`) arrow: V for Verto, from the Latin
*verto*, to change or turn into another form, and the arrowhead points the way a conversion goes, from
the source file to the result. The artwork is Juan's own vector file, used as supplied; do not redraw it
from memory or regenerate it. The name and logo story for users is in the main [README](../README.md).

The icon files still carry their upstream `filee.*` names. That is deliberate, the same as the internal
`Filee.*` project names, so the fork's history stays traceable; the picture inside them is the Verto V.

| File | What it is | Used for |
|---|---|---|
| `src/Filee.App/Assets/Icons/filee.png` | 512 px export of the Verto V on its charcoal tile | About page, main window header, dialogs |
| `src/Filee.App/Assets/Icons/filee.ico` | Several sizes in one file, see below | Window, taskbar, and tray icons, and the `.exe` icon |

The folder `src/Filee.App/Assets` is embedded into the app, so keep other files (notes, working files)
out of it. The upstream donut artwork (`filee.svg`, `filee-menubar.svg`, `filee-menubar.png`) is not the
Verto logo and must not be used as one; if it is still in the tree, it is a leftover to remove, not a
source to export from.

## The `.ico` frames

`filee.ico` must contain **256, 64, 48, 32, 24, and 16 px** (128 px is welcome too). Windows picks the
frame that fits the size it needs (16, 24, 32, and 48 px at 100 to 200 percent display scaling) and
shrinks a bigger one when a size is missing, which blurs it. The 24 px frame is the one used at 150
percent scaling (title bar, Explorer's details view, the Start menu list). Check the small frames by eye
at their real size; a downscaled V that turns to mush at 16 px is a defect, not a detail.

With [ImageMagick](https://imagemagick.org) (`magick`):

```powershell
magick filee.ico frame-%d.png                                  # take the frames out to check them
magick 256.png 64.png 48.png 32.png 24.png 16.png filee.ico    # put the frames back, biggest first
magick identify filee.ico                                      # lists the frames: check all six sizes are there
```

When the logo changes, replace the PNG and every ICO frame from Juan's supplied artwork in one change,
then check the taskbar, title bar, tray, and Explorer icons at 100, 150, and 200 percent scaling before
calling it done.
