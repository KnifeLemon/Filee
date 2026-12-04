"""Filee "Remove BG" backend, built on rembg (https://github.com/danielgatis/rembg, MIT).

Reads one JSON job per line from stdin: {"input": "...", "output": "..."}.
Writes one JSON result per line to stdout: {"ok": true, "output": "..."} or {"ok": false, "error": "..."}.
An existing file is never overwritten: " (2)", " (3)" ... is added to the name.
The model is loaded once and downloaded on first use.
"""
import json
import os
import sys

# Apache-2.0 weights. rembg's own default (bria-rmbg) needs a paid licence for commercial use.
MODEL = "isnet-general-use"


def save_new(image, wanted):
    stem, ext = os.path.splitext(wanted)
    number = 1
    while True:
        path = wanted if number == 1 else f"{stem} ({number}){ext}"
        try:
            handle = open(path, "xb")
        except FileExistsError:
            number += 1
            continue
        try:
            with handle:
                image.save(handle, "PNG")
        except BaseException:
            os.remove(path)
            raise
        return path


def main():
    # Keep stdout for results only; anything the libraries print goes to stderr.
    results = sys.stdout
    sys.stdout = sys.stderr

    session = None
    for line in sys.stdin:
        if not line.strip():
            continue
        try:
            job = json.loads(line)
            from PIL import Image, ImageOps
            from rembg import new_session, remove

            if session is None:
                session = new_session(MODEL)
            with Image.open(job["input"]) as source:
                picture = ImageOps.exif_transpose(source).convert("RGBA")
            reply = {"ok": True, "output": save_new(remove(picture, session=session), job["output"])}
        except Exception as error:  # one bad picture must not stop the rest
            reply = {"ok": False, "error": str(error) or type(error).__name__}
        results.write(json.dumps(reply) + "\n")
        results.flush()


if __name__ == "__main__":
    sys.stdin.reconfigure(encoding="utf-8-sig")
    sys.stdout.reconfigure(encoding="utf-8")
    main()
