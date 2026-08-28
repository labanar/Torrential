/**
 * Best-effort BitTorrent client identification from an Azureus-style peer id
 * ("-qB4520-…"). Returns a display name and a short chip code.
 */
const CLIENTS: Record<string, [string, string]> = {
  qB: ["qBittorrent", "qB"],
  TR: ["Transmission", "TR"],
  DE: ["Deluge", "DE"],
  lt: ["libtorrent", "lt"],
  LT: ["libtorrent", "LT"],
  UT: ["µTorrent", "µT"],
  AZ: ["Vuze", "AZ"],
  BC: ["BitComet", "BC"],
  TX: ["Tixati", "TX"],
  TO: ["Torrential", "TO"],
};

export function identifyClient(peerId: string): { name: string; code: string } {
  const m = /^-([A-Za-z]{2})(\d{4})-/.exec(peerId);
  if (!m) return { name: "Unknown client", code: "??" };
  const known = CLIENTS[m[1]];
  const version = m[2]
    .split("")
    .slice(0, 3)
    .join(".")
    .replace(/^0/, "");
  if (!known) return { name: `${m[1]} ${version}`, code: m[1] };
  return { name: `${known[0]} ${version}`, code: known[1] };
}
