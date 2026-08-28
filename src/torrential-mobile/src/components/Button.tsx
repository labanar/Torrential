import React from "react";
import { Pressable, StyleSheet, Text, View, ViewStyle } from "react-native";
import { accentAlpha, colors, font } from "../theme";

type Variant = "primary" | "secondary" | "ghost";

/** Nocturne .btn — primary (accent outline), secondary (divider outline), ghost */
export function Button({
  label,
  onPress,
  variant = "secondary",
  disabled,
  icon,
  style,
}: {
  label: string;
  onPress?: () => void;
  variant?: Variant;
  disabled?: boolean;
  icon?: React.ReactNode;
  style?: ViewStyle;
}) {
  const textColor =
    variant === "secondary" ? colors.text : colors.accent;
  return (
    <Pressable
      onPress={onPress}
      disabled={disabled}
      accessibilityRole="button"
      style={({ pressed }) => [
        styles.base,
        variant === "primary" && styles.primary,
        variant === "secondary" && styles.secondary,
        pressed && variant === "primary" && { backgroundColor: accentAlpha(22) },
        pressed && variant === "secondary" && {
          backgroundColor: "rgba(244,246,249,0.14)",
        },
        pressed && variant === "ghost" && { backgroundColor: accentAlpha(18) },
        disabled && { opacity: 0.45 },
        style,
      ]}
    >
      {icon ? <View>{icon}</View> : null}
      <Text style={[styles.label, { color: textColor }]}>{label}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  base: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: 6,
    paddingVertical: 9,
    paddingHorizontal: 12,
    borderRadius: 8,
    borderWidth: 1,
    borderColor: "transparent",
  },
  primary: { borderColor: colors.accent },
  secondary: { borderColor: "rgba(244,246,249,0.16)" },
  label: { fontSize: 14, fontFamily: font.medium },
});
