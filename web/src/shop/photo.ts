import { t } from '../i18n';

/** A phone takes photos of several megabytes. They are made small here, before they travel, and lose the place and time that a phone writes into them. */
export async function smaller(file: Blob, side: number): Promise<Blob> {
  const image = await createImageBitmap(file).catch(() => { throw new Error(t('This file is not a photo that the browser can read. Try a JPEG or PNG.')); });
  const scale = Math.min(1, side / Math.max(image.width, image.height));
  const canvas = document.createElement('canvas');
  canvas.width = Math.max(1, Math.round(image.width * scale)); canvas.height = Math.max(1, Math.round(image.height * scale));
  const c = canvas.getContext('2d')!;
  c.fillStyle = '#fff'; c.fillRect(0, 0, canvas.width, canvas.height); // A JPEG has no transparency.
  c.drawImage(image, 0, 0, canvas.width, canvas.height);
  for (const quality of [0.85, 0.7, 0.5]) {
    const small = await new Promise<Blob | null>(done => canvas.toBlob(done, 'image/jpeg', quality));
    if (small && small.size <= 600_000) return small;
  }
  throw new Error(t('This photo is too large. Take a smaller one.'));
}
