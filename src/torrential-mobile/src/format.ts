export function formatBytes(b: number): string {
  if (b >= 1e12) return (b / 1e12).toFixed(2) + " TB";
  if (b >= 1e9) return (b / 1e9).toFixed(2) + " GB";
  if (b >= 1e6) return (b / 1e6).toFixed(1) + " MB";
  if (b >= 1e3) return (b / 1e3).toFixed(0) + " KB";
  return Math.round(b) + " B";
}

export function formatRate(bps: number): string {
  if (bps >= 1e6) return (bps / 1e6).toFixed(1) + " MB/s";
  return (bps / 1e3).toFixed(0) + " KB/s";
}

/** "1h 12m left" — empty string when not applicable */
export function formatEta(
  totalSizeBytes: number,
  progress: number,
  downloadRate: number,
  isDownloading: boolean
): string {
  if (!isDownloading) return "";
  if (downloadRate < 1) return "—";
  const s = (totalSizeBytes * (1 - progress)) / downloadRate;
  if (s > 86400 * 9) return "∞";
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  if (h > 0) return `${h}h ${m}m left`;
  if (m > 0) return `${m}m ${Math.floor(s % 60)}s left`;
  return `${Math.floor(s)}s left`;
}

export function formatPct(progress: number): string {
  return (progress * 100).toFixed(1) + "%";
}

export function formatDate(iso: string | null | undefined): string {
  if (!iso) return "—";
  const d = new Date(iso);
  if (isNaN(d.getTime())) return "—";
  return d.toLocaleDateString(undefined, { month: "short", day: "numeric" });
}
