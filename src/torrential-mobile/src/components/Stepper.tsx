import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { Minus, Plus } from "phosphor-react-native";
import { colors, font } from "../theme";
import { IconButton } from "./IconButton";

/** Settings/limits row: label + hint left, minus / value / plus right */
export function StepperRow({
  label,
  hint,
  value,
  onDecrement,
  onIncrement,
  valueWidth = 84,
}: {
  label: string;
  hint?: string;
  value: string;
  onDecrement: () => void;
  onIncrement: () => void;
  valueWidth?: number;
}) {
  return (
    <View style={styles.row}>
      <View style={styles.labels}>
        <Text style={styles.label}>{label}</Text>
        {hint ? <Text style={styles.hint}>{hint}</Text> : null}
      </View>
      <View style={styles.controls}>
        <IconButton onPress={onDecrement} accessibilityLabel={`Decrease ${label}`}>
          <Minus size={16} color={colors.text} />
        </IconButton>
        <Text style={[styles.value, { minWidth: valueWidth }]}>{value}</Text>
        <IconButton onPress={onIncrement} accessibilityLabel={`Increase ${label}`}>
          <Plus size={16} color={colors.text} />
        </IconButton>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  row: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    gap: 10,
    paddingVertical: 11,
    borderBottomWidth: 1,
    borderBottomColor: colors.neutral800,
  },
  labels: { flex: 1, minWidth: 0 },
  label: { fontSize: 13, fontFamily: font.medium, color: colors.text },
  hint: {
    fontSize: 11,
    fontFamily: font.regular,
    color: colors.neutral400,
    marginTop: 1,
  },
  controls: { flexDirection: "row", alignItems: "center" },
  value: {
    textAlign: "center",
    fontSize: 13,
    fontFamily: font.mono,
    fontWeight: "500",
    color: colors.accent200,
  },
});
