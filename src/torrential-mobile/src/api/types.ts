/** Mirrors Torrential.Web API view-models (camelCase JSON). */

export interface ApiResponse<T> {
  data?: T;
  error?: { code: string; message?: string };
}

export type TorrentStatus =
  | "Idle"
  | "Verifying"
  | "Running"
  | "Stopped"
  | "Copying"
  | "FetchingMetadata"
  | "Error";

export interface PeerSummaryVm {
  peerId: string;
  ipAddress: string;
  port: number;
  bytesDownloaded: number;
  bytesUploaded: number;
  isSeed: boolean;
  progress: number;
}

export interface TorrentSummaryVm {
  infoHash: string;
  name: string;
  status: string;
  progress: number;
  totalSizeBytes: number;
  bytesDownloaded: number;
  bytesUploaded: number;
  downloadRate: number;
  uploadRate: number;
  peers: PeerSummaryVm[];
}

export interface BitfieldVm {
  pieceCount: number;
  haveCount: number;
  /** Base64-encoded bitfield, MSB-first within each byte */
  bitfield: string;
}

export interface TorrentFileVm {
  id: number;
  filename: string;
  size: number;
  isSelected: boolean;
}

export interface TorrentDetailVm {
  infoHash: string;
  name: string;
  status: string;
  progress: number;
  totalSizeBytes: number;
  bytesDownloaded: number;
  bytesUploaded: number;
  downloadRate: number;
  uploadRate: number;
  peers: PeerSummaryVm[];
  bitfield: BitfieldVm;
  files: TorrentFileVm[];
  downloadPath: string | null;
  dateAdded: string;
  dateCompleted: string | null;
  dateFirstSeeded: string | null;
  desiredSeedTimeDays: number | null;
  totalSeededSeconds: number;
}

export interface TorrentPreviewFileVm {
  id: number;
  filename: string;
  sizeBytes: number;
  defaultSelected: boolean;
}

export interface TorrentPreviewVm {
  name: string;
  infoHash: string;
  totalSizeBytes: number;
  files: TorrentPreviewFileVm[];
}

export interface FileSettings {
  downloadPath: string;
  completedPath: string;
}

export interface TcpListenerSettings {
  enabled: boolean;
  port: number;
}

export interface ConnectionSettings {
  maxConnectionsPerTorrent: number;
  maxConnectionsGlobal: number;
  maxHalfOpenConnections: number;
}

export interface SeedSettings {
  desiredSeedTimeDays: number;
}
