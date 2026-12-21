---
name: verto
description: Convert files offline with the Verto command-line tool (documents, PDF, images, spreadsheets, Markdown). Use when the user asks to convert a file to another format, check whether Verto can convert a format, or read Verto's JSON result. Not for editing file contents, and not for video, audio, archives, or ebooks, which Verto does not handle.
---

# Verto

Verto is a personal fork of Filee by Myeonggu Kim (KnifeLemon), for Windows. It converts files offline:
documents, PDFs, images, spreadsheets, and Markdown. The `verto` command shares formats and presets with
the Verto app.

On Windows, run `verto` if it is on PATH, or `cli\verto.cmd` (or `verto-cli.exe`) from the Verto folder by
its full path.

## 1. Check that Verto is installed

```sh
verto version
```

It prints something like `verto 1.0.0` and exits with 0. If the command doesn't exist and you can't find the
install, tell the user Verto is at https://github.com/juanKuganda/Filee2 and stop. Do not send them to
filee.sh: that is upstream Filee, a different program.

## 2. Check the conversion first

Ask Verto what a format can become before you convert:

```sh
verto formats md --json
```

Look at two lists in the result:

- `targets`: formats Verto can make right now.
- `withEngines`: formats Verto can make once an optional engine is installed. Verto offers no optional
  engine downloads in the app, so treat a target that is only in `withEngines` as unavailable unless the
  user says the engine is already installed.
- `needsEngines`: for each target in `withEngines`, the engines it needs.

If the target is in neither list, Verto can't do this conversion. Say so instead of trying. In particular,
Verto does not convert video, audio, archives, ebooks, CAD, 3D, fonts, or subtitles.

## 3. Convert

Always pass `--json --quiet` and `-o <folder>`:

```sh
verto convert <files or folders...> --to <format> -o <folder> --json --quiet
```

Why `--quiet`: without it `--json` also writes progress events to stderr, one object per line, which get in
the way when a shell merges stderr into stdout. The JSON result on stdout stays the same.

Why `-o`: results land in one folder you chose instead of wherever the app's output settings put them
(usually next to the originals), so you can find them.

Other useful flags: `--preset <preset>` instead of `--to` (see `verto presets --json`), `-r` for sub
folders, `--sort <name|name-desc|modified|modified-desc|created|created-desc>` for the order files merge
in, `--skip` to leave existing outputs alone, `--overwrite` to replace them. By default Verto adds a number
rather than overwriting.

## 4. Read the result

Exit code 0 doesn't mean every file was converted. It means no file failed or was cancelled. Always read the
JSON on stdout.

| Exit code | Meaning | What to do |
|---|---|---|
| 0 | No file failed or was cancelled | Check `converted` and each file's `state`. A `skipped` file was not converted. |
| 1 | Some files failed or were cancelled | Read `error` (and `needsEngines`, if any) on each file whose `state` is `failed` or `cancelled`. |
| 2 | Wrong arguments or a missing input | Fix the command. Read `error` and `errorKey` in the JSON on stdout. |
| 3 | Nothing to convert | Check the input paths. The JSON on stdout has `errorKey` `cli.no_files`. |

With exit code 2 or 3 the JSON is only `error` (the message, in English) and `errorKey`:

- `cli.usage`: the command itself is wrong (an unknown option, a missing value, a target that can't be written). Fix it from `error`.
- `cli.not_found`: an input doesn't exist. `paths` lists every missing one. Check them with the user.
- `cli.no_files`: the inputs hold no files to convert.
- `cli.unknown_format`, `cli.unknown_preset`, `cli.unknown_engine`: the name is wrong. Pick one from `verto formats --json`, `verto presets --json` or `verto engines --json`.
- `cli.watch_failed`: `verto watch` couldn't watch the folder. In `watch --json` every error is an `{"event":"error", …}` line with the same fields.

In the JSON:

- `converted`, `skipped`, `failed`: counts for the whole run. `failed` also counts cancelled files.
- `files[].state`: `done`, `skipped`, `failed` or `cancelled` for each source.
- `files[].outputs`: the paths that were written. Use these exactly. Don't guess output names.

A file is converted only when its `state` is `done` and `outputs` isn't empty.

## 5. When a file fails

- If the failed file has `needsEngines`, Verto is missing an engine for this conversion. Verto does not
  download optional engines, so tell the user which engine it names and that this conversion is not
  available in Verto as installed.
- If the file's `state` is `cancelled`, the run was stopped before it finished. Tell the user it wasn't converted.
