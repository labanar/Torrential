import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";
import Animated, { FadeIn, FadeOut, ZoomIn } from "react-native-reanimated";
import { Archive, Trash } from "phosphor-react-native";
import { formatBytes } from "../format";
import { colors, font } from "../theme";
import { Button } from "../components/Button";

export function RemoveDialog({
  name,
  downloadedBytes,
  onKeepFiles,
  onDeleteFiles,
  onCancel,
}: {
  name: string;
  downloadedBytes: number;
  onKeepFiles: () => void;
  onDeleteFiles: () => void;
  onCancel: () => void;
}) {
  return (
    <View style={StyleSheet.absoluteFill}>
      <Animated.View
        entering={FadeIn.duration(180)}
        exiting={FadeOut.duration(150)}
        style={styles.backdrop}
      >
        <Pressable style={StyleSheet.absoluteFill} onPress={onCancel} />
      </Animated.View>
      <View style={styles.center} pointerEvents="box-none">
        <Animated.View entering={ZoomIn.duration(180)} style={styles.dialog}>
          <Text style={styles.title}>Remove torrent</Text>
          <Text style={styles.name} numberOfLines={1}>
            {name}
          </Text>
          <Text style={styles.body}>
            Removes it from the list. Choose what happens to the downloaded
            data ({formatBytes(downloadedBytes)}).
          </Text>
          <View style={{ gap: 8 }}>
            <Button
              label="Remove, keep files"
              variant="secondary"
              onPress={onKeepFiles}
              icon={<Archive size={16} color={colors.text} />}
            />
            <Button
              label="Remove and delete files"
              variant="secondary"
              onPress={onDeleteFiles}
              icon={<Trash size={16} color={colors.text} />}
            />
            <Button label="Cancel" variant="ghost" onPress={onCancel} />
          </View>
        </Animated.View>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  backdrop: {
    position: "absolute",
    top: 0,
    left: 0,
    right: 0,
    bottom: 0,
    backgroundColor: colors.scrim,
  },
  center: {
    position: "absolute",
    top: 0,
    left: 0,
    right: 0,
    bottom: 0,
    alignItems: "center",
    justifyContent: "center",
    padding: 26,
  },
  dialog: {
    width: "100%",
    backgroundColor: colors.neutral900,
    borderWidth: 1,
    borderColor: colors.neutral700,
    borderRadius: 14,
    paddingTop: 18,
    paddingHorizontal: 18,
    paddingBottom: 14,
    shadowColor: "#000",
    shadowOpacity: 0.65,
    shadowRadius: 20,
    shadowOffset: { width: 0, height: 16 },
    elevation: 16,
  },
  title: { fontSize: 16, fontFamily: font.medium, color: colors.text },
  name: {
    fontSize: 12,
    fontFamily: font.mono,
    color: colors.neutral300,
    marginTop: 6,
  },
  body: {
    fontSize: 12,
    lineHeight: 18,
    fontFamily: font.regular,
    color: colors.neutral400,
    marginTop: 8,
    marginBottom: 14,
  },
});
