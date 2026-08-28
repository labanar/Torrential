import { Platform } from "react-native";

/**
 * Torrential mobile theme — matches the web UI's dark palette
 * (src/torrential-ui-vite/src/index.css .dark tokens): near-black
 * blue-gray ground with the green primary (hsl(142 72% 45%)).
 */
export const colors = {
  bg: "#090a0c", // web --background 220 16% 4%
  surface: "#16181d", // web --secondary 220 12% 10%
  text: "#f4f6f9", // web --foreground
  accent: "#22c55e", // web --primary 142 72% 45%

  neutral100: "#f3f6fa",
  neutral200: "#e4e9f0",
  neutral300: "#c8d0dc",
  neutral400: "#94a0b1", // ≈ web --muted-foreground
  neutral500: "#6b7788",
  neutral600: "#4d5666",
  neutral700: "#363d49",
  neutral800: "#23272f", // ≈ web --border
  neutral900: "#14161b", // ≈ web --card

  accent100: "#dcfce7",
  accent200: "#bbf7d0",
  accent300: "#86efac",
  accent400: "#4ade80",
  accent500: "#22c55e",
  accent600: "#16a34a",
  accent700: "#15803d",
  accent800: "#166534",
  accent900: "#14532d",

  /** sheet / dialog scrim */
  scrim: "rgba(5,6,9,0.62)",
} as const;

/** translucent accent, like color-mix(accent P%, transparent) */
export const accentAlpha = (pct: number) =>
  `rgba(34,197,94,${(pct / 100).toFixed(3)})`;

export const radius = {
  sm: 4,
  md: 8,
  lg: 14,
  card: 12,
} as const;

export const font = {
  /** Inter static weights loaded in App.tsx */
  regular: "Inter_400Regular",
  medium: "Inter_500Medium",
  semibold: "Inter_600SemiBold",
  /** data / rates */
  mono: Platform.select({ ios: "Menlo", default: "monospace" }) as string,
} as const;
