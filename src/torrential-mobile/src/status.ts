export type UiStatus =
  | "downloading"
  | "seeding"
  | "verifying"
  | "copying"
  | "fetching"
  | "stopped"
  | "error";

export interface StatusInfo {
  ui: UiStatus;
  label: string;
  /** which .tag variant the design assigns */
  tag: "accent" | "outline" | "neutral";
  /** true → show pause icon, false → play icon */
  active: boolean;
}

/** Map backend TorrentStatus + progress onto the design's display statuses. */
export function statusInfo(status: string, progress: number): StatusInfo {
  switch (status) {
    case "Running":
      return progress >= 1
        ? { ui: "seeding", label: "Seeding", tag: "outline", active: true }
        : {
            ui: "downloading",
            label: "Downloading",
            tag: "accent",
            active: true,
          };
    case "Verifying":
      return { ui: "verifying", label: "Verifying", tag: "accent", active: true };
    case "Copying":
      return { ui: "copying", label: "Copying", tag: "accent", active: true };
    case "FetchingMetadata":
      return {
        ui: "fetching",
        label: "Fetching metadata",
        tag: "accent",
        active: true,
      };
    case "Error":
      return { ui: "error", label: "Error", tag: "neutral", active: false };
    case "Idle":
    case "Stopped":
    default:
      return { ui: "stopped", label: "Stopped", tag: "neutral", active: false };
  }
}
