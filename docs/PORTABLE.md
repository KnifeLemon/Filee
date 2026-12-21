> **Verto note:** this document comes from upstream Filee. Verto is a personal fork of Filee by Myeonggu Kim (KnifeLemon) with a smaller scope (documents, PDFs, images, spreadsheets, and Markdown on Windows), so parts below that describe other formats, platforms, engines, or update channels do not apply to Verto. Internal names such as `Filee.*` are kept on purpose. For Verto itself, see the main [README](../README.md) and [VERTO-INSTALLER.md](VERTO-INSTALLER.md).

### True portable mode

Portable release archives include an empty `filee.portable` beside `Filee.exe` (or the `Filee` executable on Linux).
For other copies, create this marker before starting Filee to enable portable mode.
On macOS, put the marker beside `Filee.app`, outside the bundle. Settings, downloaded engines and logs then live
in a `data` folder beside the marker. Both the app and CLI use it. Login startup and file-manager integration
are disabled, leaving an installed copy's entries untouched. The data folder must be writable; Filee reports
an error instead of falling back to the user profile.

Conversion work folders, temporary files and engine caches keep their existing behavior and locations.
A proxy set in Settings → General → Network is kept in `data/settings.json` as well, so the copy downloads engines
and updates through it on any computer without touching that computer's proxy settings.
An explicit `FILEE_DATA_DIR` still takes precedence.
Installer packages keep using the normal user profile. A distribution package made from the Linux archive must
leave out `filee.portable` and any `data` folder (`installer/linux/INSTALL.txt` says so for packagers), or every user
of it gets portable mode in a folder they can't write to. When the data folder can't be written, Filee shows the
error in the UI language's fonts and writes it to stderr too, with the cause, since the log would be in that folder.
On Windows and Linux, use the update option in Filee to update a marked copy in place. Filee keeps
`filee.portable` and `data` and removes the backup after restarting. On macOS, replace the application
bundle manually and keep `filee.portable` and `data` beside it.

### Bringing existing data along

Close the previous Filee copy before starting the portable app. If portable data has no settings, library,
history or downloaded engines and the normal profile contains `settings.json`, the app offers a one-time import.
It copies settings, presets, profiles, history and downloaded engines, with percentage progress. Originals stay
untouched. Settings, presets, profiles and history each have their own checkbox; downloaded engines are one
additional group, including shared dependencies. Available choices are selected by default. The engines choice
shows their size when it can be measured. Custom profiles may need their matching presets; import both to keep
custom actions. History can be excluded independently. Unselected engines can be installed later; without imported
settings, normal setup opens.
Choose **Import existing data** to copy the selected categories, or **Start fresh** to use defaults and
remember that choice. This appears before Home and engine setup. A failed copy can be retried;
existing portable data is never overwritten. Start the desktop app before using the CLI if you want to import.
Custom engine paths remain external; downloaded copies travel with the portable folder.

If this same executable previously registered startup or file-manager integration, the app asks before
removing those entries. Entries targeting another executable are preserved. Cleanup is offered independently of
import, so declining import does not hide obsolete integration. Declining cleanup is remembered in
`data/.portable-cleanup-decided`, so the app does not ask on every launch. Remove that file to be asked again.
A failed cleanup can be retried in the dialog. Closing the dialog also remembers a declined cleanup.
`--uninstall-cleanup` removes only this copy's entries, regardless of the remembered choice.

On Linux, cleanup checks autostart, Thunar actions and shortcuts, and the Thunar, Nautilus, Nemo, KDE and Flea file-manager
entries. On macOS, it checks the LaunchAgent and legacy Automator Quick Action. The shared Finder service preference
is left alone because it does not identify a specific executable. Cleanup recognizes the command formats Filee
generated; malformed or unrecognized entries and linked files are preserved. Removing a macOS LaunchAgent prevents
future login starts; it does not terminate an already running copy.

### macOS quarantine

Extract the tar.gz into a writable folder and keep the marker beside `Filee.app`. Finder can launch a quarantined
app from an App Translocation path, where the marker is not visible. After verifying the download's source and
checksum, remove quarantine from the extracted app before launching:

```sh
xattr -dr com.apple.quarantine /path/to/Filee.app
```

The .dmg is an installation image, not a writable portable folder. Installation copies only the app bundle.
