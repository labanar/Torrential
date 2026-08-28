/**
 * Decode a base64 BitTorrent bitfield (MSB-first per byte) and downsample it
 * into a fixed number of buckets for the piece-map grid. Each bucket is the
 * fraction [0..1] of its pieces that are verified.
 */
export function bitfieldToBuckets(
  base64: string,
  pieceCount: number,
  bucketCount: number
): number[] {
  const buckets = new Array<number>(bucketCount).fill(0);
  if (pieceCount <= 0 || !base64) return buckets;

  let bytes: Uint8Array;
  try {
    const bin = globalThis.atob(base64);
    bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  } catch {
    return buckets;
  }

  const counts = new Array<number>(bucketCount).fill(0);
  const totals = new Array<number>(bucketCount).fill(0);
  for (let piece = 0; piece < pieceCount; piece++) {
    const byte = bytes[piece >> 3] ?? 0;
    const have = (byte & (0x80 >> (piece & 7))) !== 0;
    const bucket = Math.min(
      bucketCount - 1,
      Math.floor((piece / pieceCount) * bucketCount)
    );
    totals[bucket]++;
    if (have) counts[bucket]++;
  }
  for (let i = 0; i < bucketCount; i++)
    buckets[i] = totals[i] > 0 ? counts[i] / totals[i] : 0;
  return buckets;
}
