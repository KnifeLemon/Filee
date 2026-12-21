import { mkdir, copyFile, rm } from 'node:fs/promises';
const out = new URL('./dist/', import.meta.url);
await rm(out, { recursive: true, force: true });
await mkdir(out, { recursive: true });
for (const name of ['index.html', 'style.css', 'app.mjs', 'convert.mjs']) {
  await copyFile(new URL('./' + name, import.meta.url), new URL(name, out));
}
await copyFile(new URL('../LICENSE', import.meta.url), new URL('LICENSE.txt', out));
