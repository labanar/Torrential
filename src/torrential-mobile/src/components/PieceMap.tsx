import React, { useState } from "react";
import { LayoutChangeEvent, View } from "react-native";
import { Canvas, RoundedRect } from "@shopify/react-native-skia";
import { colors } from "../theme";

export const PIECE_MAP_BUCKETS = 130;
const COLS = 26;
const CELL = 10;
const GAP = 3;
const DESIGN_W = COLS * (CELL + GAP) - GAP;

/**
 * Piece map: 130 rounded cells, 26 per row. Real torrents have arbitrary
 * piece counts, so each cell is a bucket and its accent opacity is the
 * verified fraction inside that bucket (design: have = accent at 92%).
 */
export function PieceMap({ buckets }: { buckets: number[] }) {
  const [width, setWidth] = useState(0);
  const onLayout = (e: LayoutChangeEvent) =>
    setWidth(e.nativeEvent.layout.width);

  const scale = width > 0 ? width / DESIGN_W : 0;
  const rows = Math.ceil(buckets.length / COLS);
  const height = (rows * (CELL + GAP) - GAP) * scale;

  return (
    <View style={{ width: "100%", height: height || 60 }} onLayout={onLayout}>
      {width > 0 && (
        <Canvas style={{ width, height }}>
          {buckets.map((frac, i) => {
            const x = (i % COLS) * (CELL + GAP) * scale;
            const y = Math.floor(i / COLS) * (CELL + GAP) * scale;
            return (
              <React.Fragment key={i}>
                <RoundedRect
                  x={x}
                  y={y}
                  width={CELL * scale}
                  height={CELL * scale}
                  r={2.5 * scale}
                  color={colors.neutral800}
                />
                {frac > 0 && (
                  <RoundedRect
                    x={x}
                    y={y}
                    width={CELL * scale}
                    height={CELL * scale}
                    r={2.5 * scale}
                    color={colors.accent}
                    opacity={0.92 * frac}
                  />
                )}
              </React.Fragment>
            );
          })}
        </Canvas>
      )}
    </View>
  );
}
