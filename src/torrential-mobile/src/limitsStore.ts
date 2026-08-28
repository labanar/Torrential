import { useCallback, useSyncExternalStore } from "react";

/**
 * Per-torrent limit overrides. The backend has no per-torrent limits API yet
 * (see design handoff), so these live in app memory only; the UI is wired so
 * a future settings surface can persist them.
 */
export interface TorrentLimits {
  /** MB/s, 0 = unlimited */
  dl: number;
  /** MB/s, 0 = unlimited */
  ul: number;
  /** KB/s per peer, 0 = unlimited */
  ppdl: number;
  /** KB/s per peer, 0 = unlimited */
  ppul: number;
  /** max peer connections */
  conn: number;
}

const DEFAULTS: TorrentLimits = { dl: 0, ul: 0, ppdl: 0, ppul: 0, conn: 50 };

const store = new Map<string, TorrentLimits>();
const listeners = new Set<() => void>();

function emit() {
  listeners.forEach((l) => l());
}

export function useTorrentLimits(infoHash: string) {
  const subscribe = useCallback((cb: () => void) => {
    listeners.add(cb);
    return () => {
      listeners.delete(cb);
    };
  }, []);
  const limits = useSyncExternalStore(
    subscribe,
    () => store.get(infoHash) ?? DEFAULTS
  );
  const update = useCallback(
    (patch: (l: TorrentLimits) => TorrentLimits) => {
      store.set(infoHash, patch(store.get(infoHash) ?? DEFAULTS));
      emit();
    },
    [infoHash]
  );
  return { limits, update };
}
