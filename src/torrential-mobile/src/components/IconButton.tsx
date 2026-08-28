import React from "react";
import { Pressable, StyleSheet } from "react-native";
import { accentAlpha } from "../theme";

/** Nocturne .btn.btn-icon — 36px square hit target, accent press tint */
export function IconButton({
  onPress,
  children,
  accessibilityLabel,
  disabled,
}: {
  onPress?: () => void;
  children: React.ReactNode;
  accessibilityLabel: string;
  disabled?: boolean;
}) {
  return (
    <Pressable
      onPress={onPress}
      disabled={disabled}
      accessibilityRole="button"
      accessibilityLabel={accessibilityLabel}
      hitSlop={4}
      style={({ pressed }) => [
        styles.base,
        pressed && { backgroundColor: accentAlpha(18) },
        disabled && { opacity: 0.45 },
      ]}
    >
      {children}
    </Pressable>
  );
}

const styles = StyleSheet.create({
  base: {
    width: 36,
    height: 36,
    borderRadius: 8,
    alignItems: "center",
    justifyContent: "center",
  },
});
