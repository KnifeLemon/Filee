export const MAX_BYTES = 25 * 1024 * 1024;
export const MAX_PIXELS = 40_000_000;
export const MAX_FILES = 20;
const extensions = {'image/png':'png','image/jpeg':'jpg','image/webp':'webp'};
const inputs = new Set(['image/png','image/jpeg','image/webp','image/bmp','image/gif','image/avif','']);
export function outputName(name, mime) {
  if (!Object.hasOwn(extensions, mime)) throw new Error('Unsupported output format');
  return (name.replace(/\.[^.]+$/, '') || 'image') + '.' + extensions[mime];
}
export function validate(file) {
  if (!file.size || file.size > MAX_BYTES) throw new Error('File must be between 1 byte and 25 MB');
  if (!inputs.has(file.type) || !/\.(png|jpe?g|webp|bmp|gif|avif)$/i.test(file.name)) throw new Error('Unsupported input format');
}
export async function convertImage(file, mime, quality = .9) {
  validate(file);
  outputName(file.name, mime);
  if (!Number.isFinite(quality) || quality < 0 || quality > 1) throw new Error('Invalid quality');
  const bitmap = await createImageBitmap(file);
  try {
    if (!bitmap.width || !bitmap.height || bitmap.width * bitmap.height > MAX_PIXELS) throw new Error('Image exceeds 40 megapixels');
    const canvas = document.createElement('canvas');
    canvas.width = bitmap.width; canvas.height = bitmap.height;
    const ctx = canvas.getContext('2d');
    if (!ctx) throw new Error('Canvas unavailable');
    try {
      if (mime === 'image/jpeg') { ctx.fillStyle = '#fff'; ctx.fillRect(0, 0, canvas.width, canvas.height); }
      ctx.drawImage(bitmap, 0, 0);
      const blob = await new Promise(resolve => canvas.toBlob(resolve, mime, quality));
      if (!blob || blob.type !== mime) throw new Error('Output format not supported by this browser');
      return blob;
    } finally { canvas.width = canvas.height = 0; }
  } finally { bitmap.close(); }
}
