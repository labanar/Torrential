import React, { useState } from "react";
import {
  Pressable,
  StyleSheet,
  Text,
  TextInput,
  View,
} from "react-native";
import Animated, { FadeIn, FadeOut, SlideInDown, SlideOutDown } from "react-native-reanimated";
import * as DocumentPicker from "expo-document-picker";
import { FileArrowUp, Folder } from "phosphor-react-native";
import { useQuery } from "@tanstack/react-query";
import {
  addMagnetLink,
  addTorrentFile,
  addTorrentFromUrl,
  fetchFileSettings,
  previewTorrentFile,
  previewTorrentFromUrl,
} from "../api/client";
import { TorrentPreviewVm } from "../api/types";
import { formatBytes } from "../format";
import { colors, font } from "../theme";
import { Button } from "../components/Button";

type AddMode = "magnet" | "file" | "url";

const MODES: { key: AddMode; label: string }[] = [
  { key: "magnet", label: "Magnet" },
  { key: "file", label: ".torrent file" },
  { key: "url", label: "URL" },
];

export function AddSheet({
  onClose,
  onAdded,
}: {
  onClose: () => void;
  onAdded: () => void;
}) {
  const [mode, setMode] = useState<AddMode>("magnet");
  const [input, setInput] = useState("");
  const [preview, setPreview] = useState<TorrentPreviewVm | null>(null);
  const [pickedFile, setPickedFile] = useState<{
    uri: string;
    name: string;
  } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const fileSettings = useQuery({
    queryKey: ["settings-file"],
    queryFn: fetchFileSettings,
  });

  const switchMode = (m: AddMode) => {
    setMode(m);
    setInput("");
    setPreview(null);
    setPickedFile(null);
    setError(null);
  };

  const magnetName = (() => {
    const m = /dn=([^&]+)/.exec(input);
    if (!m) return null;
    try {
      return decodeURIComponent(m[1].replace(/\+/g, " "));
    } catch {
      return null;
    }
  })();

  const pickFile = async () => {
    setError(null);
    const result = await DocumentPicker.getDocumentAsync({
      type: ["application/x-bittorrent", "*/*"],
      copyToCacheDirectory: true,
    });
    if (result.canceled || !result.assets.length) return;
    const asset = result.assets[0];
    setPickedFile({ uri: asset.uri, name: asset.name });
    try {
      setBusy(true);
      setPreview(await previewTorrentFile(asset.uri, asset.name));
    } catch {
      setError("Could not read that .torrent file.");
      setPreview(null);
    } finally {
      setBusy(false);
    }
  };

  const previewUrl = async () => {
    if (!/^https?:\/\/.+\..+/.test(input.trim())) return;
    try {
      setBusy(true);
      setError(null);
      setPreview(await previewTorrentFromUrl(input.trim()));
    } catch {
      setError("Could not fetch a torrent from that URL.");
      setPreview(null);
    } finally {
      setBusy(false);
    }
  };

  const isMagnetShaped = input.trim().toLowerCase().startsWith("magnet:?");

  const canAdd =
    !busy &&
    ((mode === "magnet" && isMagnetShaped) ||
      (mode === "file" && pickedFile !== null) ||
      (mode === "url" && preview !== null));

  const doAdd = async () => {
    try {
      setBusy(true);
      setError(null);
      if (mode === "magnet") {
        await addMagnetLink(input.trim());
      } else if (mode === "file" && pickedFile) {
        await addTorrentFile(
          pickedFile.uri,
          pickedFile.name,
          preview?.files.map((f) => f.id)
        );
      } else if (mode === "url") {
        await addTorrentFromUrl(input.trim());
      }
      onAdded();
    } catch (e) {
      // Magnet rejections carry server-written, user-ready copy.
      setError(
        mode === "magnet" && e instanceof Error
          ? e.message
          : "Failed to add torrent."
      );
      setBusy(false);
    }
  };

  return (
    <View style={StyleSheet.absoluteFill}>
      <Animated.View
        entering={FadeIn.duration(180)}
        exiting={FadeOut.duration(150)}
        style={styles.backdrop}
      >
        <Pressable style={StyleSheet.absoluteFill} onPress={onClose} />
      </Animated.View>
      <Animated.View
        entering={SlideInDown.duration(260)}
        exiting={SlideOutDown.duration(200)}
        style={styles.sheet}
      >
        <View style={styles.handle} />
        <Text style={styles.title}>Add torrent</Text>

        <View style={styles.segmented}>
          {MODES.map((m) => (
            <Pressable
              key={m.key}
              style={[styles.segment, mode === m.key && styles.segmentActive]}
              onPress={() => switchMode(m.key)}
            >
              <Text
                style={[
                  styles.segmentLabel,
                  { color: mode === m.key ? colors.text : colors.neutral400 },
                ]}
              >
                {m.label}
              </Text>
            </Pressable>
          ))}
        </View>

        {mode === "magnet" && (
          <>
            <TextInput
              style={[styles.input, styles.textarea]}
              placeholder="magnet:?xt=urn:btih:…"
              placeholderTextColor={colors.neutral500}
              value={input}
              onChangeText={setInput}
              multiline
              numberOfLines={3}
              autoCapitalize="none"
              autoCorrect={false}
            />
            {isMagnetShaped && (
              <PreviewCard
                name={magnetName ?? "Unnamed torrent"}
                meta="Magnet link — name and files appear once metadata arrives"
                path={fileSettings.data?.downloadPath}
              />
            )}
          </>
        )}

        {mode === "file" && (
          <Button
            label={pickedFile ? pickedFile.name : "Choose .torrent file"}
            variant="secondary"
            onPress={pickFile}
            icon={<FileArrowUp size={16} color={colors.text} />}
          />
        )}

        {mode === "url" && (
          <TextInput
            style={styles.input}
            placeholder="https://example.com/file.torrent"
            placeholderTextColor={colors.neutral500}
            value={input}
            onChangeText={setInput}
            onEndEditing={previewUrl}
            autoCapitalize="none"
            autoCorrect={false}
            keyboardType="url"
          />
        )}

        {preview && mode !== "magnet" && (
          <PreviewCard
            name={preview.name}
            meta={`${formatBytes(preview.totalSizeBytes)} · ${
              preview.files.length
            } ${preview.files.length === 1 ? "file" : "files"}`}
            path={fileSettings.data?.downloadPath}
          />
        )}

        {error && <Text style={styles.error}>{error}</Text>}

        <View style={styles.actions}>
          <Button label="Cancel" variant="ghost" onPress={onClose} style={{ flex: 1 }} />
          <Button
            label={busy ? "Adding…" : "Add torrent"}
            variant="primary"
            onPress={doAdd}
            disabled={!canAdd}
            style={{ flex: 1.6 }}
          />
        </View>
      </Animated.View>
    </View>
  );
}

function PreviewCard({
  name,
  meta,
  path,
}: {
  name: string;
  meta: string;
  path?: string;
}) {
  return (
    <View style={styles.preview}>
      <Text style={styles.previewName} numberOfLines={1}>
        {name}
      </Text>
      <Text style={styles.previewMeta}>{meta}</Text>
      {path ? (
        <View style={styles.previewPathRow}>
          <Folder size={12} color={colors.neutral500} />
          <Text style={styles.previewPath} numberOfLines={1}>
            {" "}
            {path}
          </Text>
        </View>
      ) : null}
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
  sheet: {
    position: "absolute",
    left: 0,
    right: 0,
    bottom: 0,
    backgroundColor: colors.neutral900,
    borderTopWidth: 1,
    borderTopColor: colors.neutral700,
    borderTopLeftRadius: 22,
    borderTopRightRadius: 22,
    paddingTop: 14,
    paddingHorizontal: 20,
    paddingBottom: 28,
  },
  handle: {
    width: 38,
    height: 4,
    borderRadius: 2,
    backgroundColor: colors.neutral700,
    alignSelf: "center",
    marginBottom: 14,
  },
  title: {
    fontSize: 17,
    fontFamily: font.medium,
    color: colors.text,
    marginBottom: 12,
  },
  segmented: {
    flexDirection: "row",
    gap: 4,
    padding: 3,
    borderRadius: 10,
    backgroundColor: colors.bg,
    borderWidth: 1,
    borderColor: colors.neutral800,
    marginBottom: 12,
  },
  segment: {
    flex: 1,
    alignItems: "center",
    paddingVertical: 8,
    borderRadius: 8,
  },
  segmentActive: { backgroundColor: colors.neutral800 },
  segmentLabel: { fontSize: 12.5, fontFamily: font.medium },
  input: {
    minHeight: 36,
    fontFamily: font.mono,
    fontSize: 12,
    color: colors.text,
    backgroundColor: colors.surface,
    borderWidth: 1,
    borderColor: "rgba(244,246,249,0.16)",
    borderRadius: 8,
    paddingVertical: 6,
    paddingHorizontal: 10,
  },
  textarea: { minHeight: 72, textAlignVertical: "top" },
  error: {
    marginTop: 10,
    fontSize: 11.5,
    fontFamily: font.regular,
    color: "#e07a7a",
  },
  preview: {
    marginTop: 12,
    paddingVertical: 12,
    paddingHorizontal: 14,
    borderRadius: 10,
    borderWidth: 1,
    borderColor: colors.neutral700,
    backgroundColor: colors.bg,
  },
  previewName: { fontSize: 13, fontFamily: font.medium, color: colors.text },
  previewMeta: {
    fontSize: 11.5,
    fontFamily: font.regular,
    color: colors.neutral400,
    marginTop: 3,
  },
  previewPathRow: { flexDirection: "row", alignItems: "center", marginTop: 6 },
  previewPath: {
    fontSize: 11,
    fontFamily: font.mono,
    color: colors.neutral500,
  },
  actions: { flexDirection: "row", gap: 10, marginTop: 16 },
});
