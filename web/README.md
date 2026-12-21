# Filee Web (initial browser port)

This is a separate, dependency-free browser implementation of Filee's drag/drop conversion experience. The desktop code and native engines are unchanged. It does not execute the existing C# engines.

## Vercel
Import this repository in Vercel, choose the repository root (not web/), Framework Preset Other, and leave the commands/output directory in vercel.json in effect. Preview the vercel-web branch before merging. No environment variables, backend, or storage are required.

## Local verification
Use Node.js 22 or later:
```sh
node --test web/convert.test.mjs
node web/build.mjs
python3 -m http.server 8080 --directory web/dist
```
Open http://localhost:8080. Test PNG/JPEG/WebP outputs, a transparent PNG to JPEG (white background), invalid/corrupt files, multiple files, clear, and repeated conversions. Verify no file upload requests in browser developer tools. Browser decoding and encoding capabilities vary. Tests cover filename and input validation only; real browser conversion requires manual or browser integration testing.

## Scope
PNG, JPEG and WebP outputs; browser-decodable PNG, JPEG, WebP, BMP, GIF and AVIF inputs. Animation is not preserved. File size, batch and post-decode pixel limits are enforced; large compressed images can still consume memory during decoding. No document, audio, video, CAD or archive engines, OS-wide drag gestures or native filesystem writes. Downloads are user initiated. This is not full feature parity with the desktop application.

Original Filee attribution and MIT license are retained.
