import React, { useMemo, useState } from "react";
import { LayoutChangeEvent, View } from "react-native";
import { Canvas, Path, Skia } from "@shopify/react-native-skia";
import { colors } from "../theme";

function buildPath(hist: number[], max: number, w: number, h: number) {
  const path = Skia.Path.Make();
  const n = hist.length;
  if (n < 2 || w <= 0) return path;
  for (let i = 0; i < n; i++) {
    const x = (i / (n - 1)) * w;
    const y = h - 2 - (max > 0 ? hist[i] / max : 0) * (h - 6);
    if (i === 0) path.moveTo(x, y);
    else path.lineTo(x, y);
  }
  return path;
}

/**
 * Global transfer sparkline: upload 1px neutral-600 under download 1.5px
 * accent, shared y-scale (matches the design's 200×44 viewBox behavior).
 */
export function Sparkline({
  dlHist,
  ulHist,
  height = 44,
}: {
  dlHist: number[];
  ulHist: number[];
  height?: number;
}) {
  const [width, setWidth] = useState(0);
  const onLayout = (e: LayoutChangeEvent) =>
    setWidth(e.nativeEvent.layout.width);

  const max = useMemo(
    () => Math.max(1, ...dlHist, ...ulHist),
    [dlHist, ulHist]
  );
  const dlPath = useMemo(
    () => buildPath(dlHist, max, width, height),
    [dlHist, max, width, height]
  );
  const ulPath = useMemo(
    () => buildPath(ulHist, max, width, height),
    [ulHist, max, width, height]
  );

  return (
    <View style={{ height, width: "100%" }} onLayout={onLayout}>
      {width > 0 && (
        <Canvas style={{ width, height }}>
          <Path
            path={ulPath}
            style="stroke"
            strokeWidth={1}
            color={colors.neutral600}
          />
          <Path
            path={dlPath}
            style="stroke"
            strokeWidth={1.5}
            color={colors.accent}
          />
        </Canvas>
      )}
    </View>
  );
}
