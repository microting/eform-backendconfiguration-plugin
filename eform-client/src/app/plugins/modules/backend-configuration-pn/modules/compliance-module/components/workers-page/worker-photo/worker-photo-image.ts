/** The side of the stored square photo, in pixels (as Skallen scales it). */
const WORKER_PHOTO_SIDE = 400;

const JPEG_QUALITY = 0.82;

/**
 * The chosen image as the 400 × 400 JPEG the server stores: the centred square, scaled. A phone photo of several MB
 * becomes about 50 KB, and HEIC or PNG become JPEG. Rejects when the browser cannot decode the file.
 */
export async function squareJpeg(file: Blob): Promise<Blob> {
  const bitmap = await createImageBitmap(file);
  try {
    const side = Math.min(bitmap.width, bitmap.height);
    const canvas = document.createElement('canvas');
    canvas.width = WORKER_PHOTO_SIDE;
    canvas.height = WORKER_PHOTO_SIDE;
    const context = canvas.getContext('2d');
    if (!context) {
      throw new Error('No 2D canvas');
    }
    context.drawImage(bitmap, (bitmap.width - side) / 2, (bitmap.height - side) / 2, side, side,
      0, 0, WORKER_PHOTO_SIDE, WORKER_PHOTO_SIDE);
    return await new Promise<Blob>((resolve, reject) =>
      canvas.toBlob(blob => (blob ? resolve(blob) : reject(new Error('No JPEG'))), 'image/jpeg', JPEG_QUALITY));
  } finally {
    bitmap.close();
  }
}
