import React, { useEffect, useState } from "react";
import { LayoutChangeEvent, View } from "react-native";
import {
  BlurMask,
  Canvas,
  LinearGradient,
  RoundedRect,
  vec,
} from "@shopify/react-native-skia";
import {
  Easing,
  useDerivedValue,
  useSharedValue,
  withTiming,
} from "react-native-reanimated";
import { colors } from "../theme";

const BAR_HEIGHT = 5;
const RADIUS = 3;

/**
 * Torrent progress bar: 5px track on neutral-800, fill is a 90° gradient
 * accent-700 → accent, with a soft accent glow while downloading. Width
 * interpolates continuously (0.7s linear, matching the prototype cadence).
 */
export function ProgressBar({
  progress,
  glowing,
}: {
  progress: number;
  glowing: boolean;
}) {
  const [width, setWidth] = useState(0);
  const animated = useSharedValue(progress);

  useEffect(() => {
    animated.value = withTiming(progress, {
      duration: 700,
      easing: Easing.linear,
    });
  }, [progress, animated]);

  const fillWidth = useDerivedValue(
    () => Math.max(0, Math.min(1, animated.value)) * width,
    [width]
  );

  const onLayout = (e: LayoutChangeEvent) =>
    setWidth(e.nativeEvent.layout.width);

  return (
    <View style={{ height: BAR_HEIGHT, width: "100%" }} onLayout={onLayout}>
      {width > 0 && (
        <Canvas style={{ width, height: BAR_HEIGHT }}>
          <RoundedRect
            x={0}
            y={0}
            width={width}
            height={BAR_HEIGHT}
            r={RADIUS}
            color={colors.neutral800}
          />
          {glowing && (
            <RoundedRect
              x={0}
              y={0}
              width={fillWidth}
              height={BAR_HEIGHT}
              r={RADIUS}
              color={colors.accent700}
            >
              <BlurMask blur={6} style="solid" />
            </RoundedRect>
          )}
          <RoundedRect
            x={0}
            y={0}
            width={fillWidth}
            height={BAR_HEIGHT}
            r={RADIUS}
          >
            <LinearGradient
              start={vec(0, 0)}
              end={vec(width, 0)}
              colors={[colors.accent700, colors.accent]}
            />
          </RoundedRect>
        </Canvas>
      )}
    </View>
  );
}
