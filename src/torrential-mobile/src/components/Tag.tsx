import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { colors, font } from "../theme";

export type TagVariant = "accent" | "outline" | "neutral";

/** Nocturne .tag — status chip */
export function Tag({ label, variant }: { label: string; variant: TagVariant }) {
  return (
    <View style={[styles.base, variantStyles[variant].box]}>
      <Text style={[styles.text, variantStyles[variant].text]}>{label}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  base: {
    paddingHorizontal: 10,
    paddingVertical: 3,
    borderRadius: 6,
    alignSelf: "flex-start",
  },
  text: {
    fontSize: 11,
    letterSpacing: 0.22,
    fontFamily: font.regular,
  },
});

const variantStyles = {
  accent: StyleSheet.create({
    box: { backgroundColor: colors.accent800 },
    text: { color: colors.accent100 },
  }),
  outline: StyleSheet.create({
    box: {
      borderWidth: 1,
      borderColor: colors.accent,
      paddingHorizontal: 9,
      paddingVertical: 2,
      backgroundColor: "transparent",
    },
    text: { color: colors.accent },
  }),
  neutral: StyleSheet.create({
    box: { backgroundColor: colors.neutral800 },
    text: { color: colors.neutral100 },
  }),
} as const;
