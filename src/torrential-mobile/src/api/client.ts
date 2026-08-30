import Constants from "expo-constants";
import {
  ApiResponse,
  ConnectionSettings,
  FileSettings,
  SeedSettings,
  TcpListenerSettings,
  TorrentDetailVm,
  TorrentPreviewVm,
  TorrentSummaryVm,
} from "./types";

/**
 * Backend base URL. Override with the `apiBaseUrl` value in app.json
 * (expo.extra.apiBaseUrl) — a device on the LAN needs the host's IP,
 * not localhost.
 */
export const API_BASE_URL: string =
  (Constants.expoConfig?.extra?.apiBaseUrl as string | undefined) ??
  "http://localhost:5142";

async function getJson<T>(path: string): Promise<T> {
  const res = await fetch(`${API_BASE_URL}${path}`);
  if (!res.ok) throw new Error(`GET ${path} failed (${res.status})`);
  const body: ApiResponse<T> = await res.json();
  if (body.error || body.data === undefined)
    throw new Error(`GET ${path} returned error ${body.error?.code ?? ""}`);
  return body.data;
}

async function postJson(path: string, payload?: unknown): Promise<void> {
  const res = await fetch(`${API_BASE_URL}${path}`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: payload === undefined ? undefined : JSON.stringify(payload),
  });
  if (!res.ok) throw new Error(`POST ${path} failed (${res.status})`);
}

// --- torrents ---

export const fetchTorrents = () => getJson<TorrentSummaryVm[]>("/torrents");

export const fetchTorrentDetail = (infoHash: string) =>
  getJson<TorrentDetailVm>(`/torrents/${infoHash}/detail`);

export const startTorrent = (infoHash: string) =>
  postJson(`/torrents/${infoHash}/start`);

export const stopTorrent = (infoHash: string) =>
  postJson(`/torrents/${infoHash}/stop`);

export const deleteTorrent = (infoHash: string, deleteFiles: boolean) =>
  postJson(`/torrents/${infoHash}/delete`, { deleteFiles });

export const updateFileSelection = (infoHash: string, fileIds: number[]) =>
  postJson(`/torrents/${infoHash}/files/select`, { fileIds });

// --- add / preview ---

export async function previewTorrentFile(
  fileUri: string,
  fileName: string
): Promise<TorrentPreviewVm> {
  const formData = new FormData();
  formData.append("file", {
    uri: fileUri,
    name: fileName,
    type: "application/x-bittorrent",
  } as unknown as Blob);
  const res = await fetch(`${API_BASE_URL}/torrents/preview`, {
    method: "POST",
    body: formData,
  });
  if (!res.ok) throw new Error("Failed to preview torrent file");
  const body: ApiResponse<TorrentPreviewVm> = await res.json();
  if (body.error || !body.data) throw new Error("Preview returned an error");
  return body.data;
}

export async function addTorrentFile(
  fileUri: string,
  fileName: string,
  selectedFileIds?: number[]
): Promise<void> {
  const formData = new FormData();
  formData.append("file", {
    uri: fileUri,
    name: fileName,
    type: "application/x-bittorrent",
  } as unknown as Blob);
  selectedFileIds?.forEach((id) =>
    formData.append("SelectedFileIds", String(id))
  );
  const res = await fetch(`${API_BASE_URL}/torrents/add`, {
    method: "POST",
    body: formData,
  });
  if (!res.ok) throw new Error("Failed to add torrent");
}

export async function previewTorrentFromUrl(
  url: string
): Promise<TorrentPreviewVm> {
  const res = await fetch(`${API_BASE_URL}/torrents/preview-url`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ url }),
  });
  if (!res.ok) throw new Error("Failed to preview torrent from URL");
  const body: ApiResponse<TorrentPreviewVm> = await res.json();
  if (body.error || !body.data) throw new Error("Preview returned an error");
  return body.data;
}

export const addTorrentFromUrl = (url: string, selectedFileIds?: number[]) =>
  postJson("/torrents/add-url", { url, selectedFileIds });

/**
 * Adds a magnet link. Rejections are synchronous 400s whose error.message is
 * user-ready copy (invalid / v2-only / no peer sources / already added) —
 * thrown here so the sheet can show it verbatim.
 */
export async function addMagnetLink(magnetUri: string): Promise<void> {
  const res = await fetch(`${API_BASE_URL}/torrents/add-magnet`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ magnetUri }),
  });
  if (res.ok) return;
  let message = "Failed to add magnet link.";
  try {
    const body: ApiResponse<unknown> = await res.json();
    if (body.error?.message) message = body.error.message;
  } catch {
    // non-JSON error body; keep the generic message
  }
  throw new Error(message);
}

// --- settings ---

export const fetchFileSettings = () => getJson<FileSettings>("/settings/file");
export const saveFileSettings = (s: FileSettings) =>
  postJson("/settings/file", s);

export const fetchTcpSettings = () =>
  getJson<TcpListenerSettings>("/settings/tcp");
export const saveTcpSettings = (s: TcpListenerSettings) =>
  postJson("/settings/tcp", s);

export const fetchConnectionSettings = () =>
  getJson<ConnectionSettings>("/settings/connection");
export const saveConnectionSettings = (s: ConnectionSettings) =>
  postJson("/settings/connection", s);

export const fetchSeedSettings = () => getJson<SeedSettings>("/settings/seed");
export const saveSeedSettings = (s: SeedSettings) =>
  postJson("/settings/seed", s);
