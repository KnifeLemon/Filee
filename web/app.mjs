import { convertImage, outputName, MAX_FILES, validate } from './convert.mjs';
const $ = id => document.getElementById(id);
const input = $('files'), drop = $('drop'), format = $('format'), quality = $('quality'), status = $('status'), results = $('results'), convert = $('convert'), clear = $('clear');
let files = [], urls = [], busy = false;
function resetResults() { urls.forEach(url => URL.revokeObjectURL(url)); urls = []; results.replaceChildren(); }
function controls() { convert.disabled = busy || !files.length; clear.disabled = busy || !files.length; input.disabled = busy; format.disabled = busy; quality.disabled = busy || format.value === 'image/png'; }
function row(text) { const li = document.createElement('li'); li.textContent = text; results.append(li); return li; }
function select(list) {
  if (busy) return;
  resetResults(); files = [];
  for (const file of Array.from(list).slice(0, MAX_FILES)) {
    try { validate(file); files.push(file); } catch (e) { row(file.name + ': ' + e.message); }
  }
  status.textContent = files.length + ' file(s) ready.' + (list.length > MAX_FILES ? ' Only the first 20 files were considered.' : '');
  controls();
}
input.addEventListener('change', () => { select(input.files); input.value = ''; });
for (const event of ['dragenter','dragover','dragleave','drop']) drop.addEventListener(event, e => { e.preventDefault(); if (!busy) drop.classList.toggle('drag', event === 'dragenter' || event === 'dragover'); if (event === 'drop') select(e.dataTransfer.files); });
document.addEventListener('dragover', e => e.preventDefault());
document.addEventListener('drop', e => e.preventDefault());
quality.addEventListener('input', () => $('qualityValue').textContent = quality.value + '%');
format.addEventListener('change', controls);
clear.addEventListener('click', () => { files = []; resetResults(); status.textContent = ''; controls(); });
convert.addEventListener('click', async () => {
  if (busy) return;
  busy = true; controls(); resetResults();
  let completed = 0;
  const mime = format.value, q = Number(quality.value) / 100;
  try {
    for (const [i, file] of files.entries()) {
      status.textContent = 'Converting ' + (i+1) + ' of ' + files.length + '…';
      try {
        const blob = await convertImage(file, mime, q);
        const url = URL.createObjectURL(blob); urls.push(url);
        const li = row(file.name + ' — '), a = document.createElement('a');
        a.href = url; a.download = outputName(file.name, mime); a.textContent = 'Download ' + a.download; li.append(a); completed++;
      } catch (e) { row(file.name + ': ' + (e.message || 'Conversion failed')); }
    }
    status.textContent = completed + ' of ' + files.length + ' converted.';
  } finally { busy = false; controls(); }
});
controls();
