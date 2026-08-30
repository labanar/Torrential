import React, { useMemo, useState } from "react";
import {
  Pressable,
  ScrollView,
  StyleSheet,
  Text,
  View,
} from "react-native";
import {
  CaretLeft,
  Check,
  Pause,
  Play,
  SealCheck,
  Trash,
} from "phosphor-react-native";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { updateFileSelection } from "../api/client";
import { TorrentDetailVm } from "../api/types";
import { bitfieldToBuckets } from "../bitfield";
import {
  formatBytes,
  formatDate,
  formatEta,
  formatPct,
  formatRate,
} from "../format";
import { useTorrentLimits } from "../limitsStore";
import { identifyClient } from "../peers";
import { statusInfo } from "../status";
import { colors, font } from "../theme";
import { IconButton } from "../components/IconButton";
import { PieceMap, PIECE_MAP_BUCKETS } from "../components/PieceMap";
import { StepperRow } from "../components/Stepper";
import { Tag } from "../components/Tag";

type TabKey = "over" | "files" | "peers" | "limits";

const TABS: { key: TabKey; label: string }[] = [
  { key: "over", label: "Overview" },
  { key: "files", label: "Files" },
  { key: "peers", label: "Peers" },
  { key: "limits", label: "Limits" },
];

function OverviewTab({ detail }: { detail: TorrentDetailVm }) {
  const info = statusInfo(detail.status, detail.progress);
  const buckets = useMemo(
    () =>
      bitfieldToBuckets(
        detail.bitfield.bitfield,
        detail.bitfield.pieceCount,
        PIECE_MAP_BUCKETS
      ),
    [detail.bitfield]
  );
  const ratio =
    detail.bytesDownloaded > 0
      ? (detail.bytesUploaded / detail.bytesDownloaded).toFixed(2)
      : "0.00";
  const eta =
    info.ui === "downloading"
      ? formatEta(
          detail.totalSizeBytes,
          detail.progress,
          detail.downloadRate,
          true
        ).replace(" left", "")
      : "—";
  const stats: [string, string][] = [
    ["Size", formatBytes(detail.totalSizeBytes)],
    ["Downloaded", formatBytes(detail.bytesDownloaded)],
    ["Uploaded", formatBytes(detail.bytesUploaded)],
    ["Ratio", ratio],
    ["ETA", eta],
    ["Peers", String(info.ui === "stopped" ? 0 : detail.peers.length)],
    ["Added", formatDate(detail.dateAdded)],
    ["Save path", detail.downloadPath ?? "—"],
  ];

  return (
    <View>
      <View style={styles.overviewRates}>
        <View>
          <Text style={styles.rateLabel}>↓ DOWN</Text>
          <Text style={[styles.rateValue, { color: colors.accent200 }]}>
            {formatRate(detail.downloadRate)}
          </Text>
        </View>
        <View>
          <Text style={styles.rateLabel}>↑ UP</Text>
          <Text style={[styles.rateValue, { color: colors.neutral300 }]}>
            {formatRate(detail.uploadRate)}
          </Text>
        </View>
        <View style={{ marginLeft: "auto", alignItems: "flex-end" }}>
          <Text style={styles.rateLabel}>DONE</Text>
          <Text style={[styles.rateValue, { color: colors.text }]}>
            {formatPct(detail.progress)}
          </Text>
        </View>
      </View>

      <View style={styles.pieceCard}>
        <View style={styles.pieceHeader}>
          <Text style={styles.pieceHeaderText}>PIECES</Text>
          <Text style={styles.pieceHeaderText}>
            {detail.bitfield.haveCount} / {detail.bitfield.pieceCount}
          </Text>
        </View>
        {info.ui === "fetching" ? (
          <Text style={styles.waitingText}>
            Waiting for metadata — pieces appear once it arrives.
          </Text>
        ) : (
          <PieceMap buckets={buckets} />
        )}
      </View>

      <View style={{ marginTop: 16 }}>
        {stats.map(([k, v]) => (
          <View key={k} style={styles.statRow}>
            <Text style={styles.statKey}>{k}</Text>
            <Text style={styles.statValue} numberOfLines={1}>
              {v}
            </Text>
          </View>
        ))}
      </View>
    </View>
  );
}

function FilesTab({ detail }: { detail: TorrentDetailVm }) {
  const fetching = statusInfo(detail.status, detail.progress).ui === "fetching";
  const queryClient = useQueryClient();
  const selection = useMutation({
    mutationFn: (fileIds: number[]) =>
      updateFileSelection(detail.infoHash, fileIds),
    onSettled: () =>
      queryClient.invalidateQueries({
        queryKey: ["torrent-detail", detail.infoHash],
      }),
  });

  const selected = detail.files.filter((f) => f.isSelected);
  const selectedSize = selected.reduce((a, f) => a + f.size, 0);

  const toggle = (fileId: number) => {
    const next = detail.files
      .filter((f) => (f.id === fileId ? !f.isSelected : f.isSelected))
      .map((f) => f.id);
    selection.mutate(next);
  };

  if (fetching) {
    return (
      <Text style={styles.waitingText}>
        Waiting for metadata — files appear once it arrives, all selected and
        downloading.
      </Text>
    );
  }

  return (
    <View>
      <View style={styles.filesSummary}>
        <Text style={styles.filesSummaryText}>
          {selected.length} of {detail.files.length} files selected
        </Text>
        <Text style={styles.filesSummarySize}>{formatBytes(selectedSize)}</Text>
      </View>
      {detail.files.map((f) => (
        <Pressable key={f.id} style={styles.fileRow} onPress={() => toggle(f.id)}>
          <View
            style={[
              styles.checkbox,
              f.isSelected
                ? {
                    borderColor: colors.accent,
                    backgroundColor: "rgba(34,197,94,0.18)",
                  }
                : { borderColor: colors.neutral600 },
            ]}
          >
            {f.isSelected && (
              <Check size={12} color={colors.accent200} weight="bold" />
            )}
          </View>
          <Text
            style={[
              styles.fileName,
              { color: f.isSelected ? colors.text : colors.neutral500 },
            ]}
            numberOfLines={1}
          >
            {f.filename}
          </Text>
          <Text style={styles.fileSize}>{formatBytes(f.size)}</Text>
        </Pressable>
      ))}
      <Text style={styles.footnote}>
        Deselected files are skipped; already-downloaded pieces are kept.
      </Text>
    </View>
  );
}

function PeersTab({ detail }: { detail: TorrentDetailVm }) {
  const info = statusInfo(detail.status, detail.progress);
  const stopped = info.ui === "stopped";
  const seeds = detail.peers.filter((p) => p.isSeed).length;
  return (
    <View>
      <Text style={styles.filesSummaryText}>
        {stopped
          ? "No peers — torrent is stopped"
          : `${detail.peers.length} connected · ${seeds} seeds · ${
              detail.peers.length - seeds
            } leechers`}
      </Text>
      {!stopped &&
        detail.peers.map((p) => {
          const client = identifyClient(p.peerId);
          return (
            <View key={p.peerId + p.ipAddress} style={styles.peerRow}>
              <View style={styles.peerChip}>
                <Text style={styles.peerChipText}>{client.code}</Text>
              </View>
              <View style={{ flex: 1, minWidth: 0 }}>
                <View style={styles.peerAddrRow}>
                  <Text style={styles.peerAddr}>
                    {p.ipAddress}:{p.port}
                  </Text>
                  {p.isSeed && (
                    <SealCheck size={11} color={colors.accent} weight="fill" />
                  )}
                </View>
                <Text style={styles.peerClient}>
                  {client.name} · {(p.progress * 100).toFixed(0)}%
                </Text>
              </View>
              <View style={{ alignItems: "flex-end" }}>
                <Text style={styles.peerDown}>
                  ↓ {formatBytes(p.bytesDownloaded)}
                </Text>
                <Text style={styles.peerUp}>
                  ↑ {formatBytes(p.bytesUploaded)}
                </Text>
              </View>
            </View>
          );
        })}
    </View>
  );
}

function LimitsTab({ infoHash }: { infoHash: string }) {
  const { limits, update } = useTorrentLimits(infoHash);
  const fmtMb = (v: number) => (v === 0 ? "∞" : `${v} MB/s`);
  const fmtKb = (v: number) => (v === 0 ? "∞" : `${v} KB/s`);
  return (
    <View>
      <StepperRow
        label="Download limit"
        hint="this torrent"
        value={fmtMb(limits.dl)}
        onDecrement={() => update((l) => ({ ...l, dl: Math.max(0, l.dl - 1) }))}
        onIncrement={() => update((l) => ({ ...l, dl: l.dl + 1 }))}
      />
      <StepperRow
        label="Upload limit"
        hint="this torrent"
        value={fmtMb(limits.ul)}
        onDecrement={() => update((l) => ({ ...l, ul: Math.max(0, l.ul - 1) }))}
        onIncrement={() => update((l) => ({ ...l, ul: l.ul + 1 }))}
      />
      <StepperRow
        label="Per-peer download"
        hint="each peer on this torrent"
        value={fmtKb(limits.ppdl)}
        onDecrement={() =>
          update((l) => ({ ...l, ppdl: Math.max(0, l.ppdl - 50) }))
        }
        onIncrement={() => update((l) => ({ ...l, ppdl: l.ppdl + 50 }))}
      />
      <StepperRow
        label="Per-peer upload"
        hint="each peer on this torrent"
        value={fmtKb(limits.ppul)}
        onDecrement={() =>
          update((l) => ({ ...l, ppul: Math.max(0, l.ppul - 50) }))
        }
        onIncrement={() => update((l) => ({ ...l, ppul: l.ppul + 50 }))}
      />
      <StepperRow
        label="Max connections"
        hint="peers on this torrent"
        value={String(limits.conn)}
        valueWidth={64}
        onDecrement={() =>
          update((l) => ({ ...l, conn: Math.max(5, l.conn - 5) }))
        }
        onIncrement={() => update((l) => ({ ...l, conn: l.conn + 5 }))}
      />
      <Text style={styles.footnote}>
        ∞ = unlimited. Per-peer limits apply to each connection on this torrent.
      </Text>
    </View>
  );
}

export function DetailScreen({
  detail,
  onBack,
  onToggle,
  onRemove,
}: {
  detail: TorrentDetailVm;
  onBack: () => void;
  onToggle: () => void;
  onRemove: () => void;
}) {
  const [tab, setTab] = useState<TabKey>("over");
  const info = statusInfo(detail.status, detail.progress);

  return (
    <View style={{ flex: 1 }}>
      <View style={styles.header}>
        <IconButton onPress={onBack} accessibilityLabel="Back">
          <CaretLeft size={19} color={colors.text} />
        </IconButton>
        <Text style={styles.headerName} numberOfLines={1}>
          {detail.name}
        </Text>
        <Tag label={info.label} variant={info.tag} />
        <IconButton
          onPress={onToggle}
          accessibilityLabel={info.active ? "Pause" : "Resume"}
        >
          {info.active ? (
            <Pause size={17} color={colors.text} weight="fill" />
          ) : (
            <Play size={17} color={colors.text} weight="fill" />
          )}
        </IconButton>
        <IconButton onPress={onRemove} accessibilityLabel="Remove torrent">
          <Trash size={17} color={colors.text} />
        </IconButton>
      </View>

      <View style={styles.tabBar}>
        {TABS.map((t) => (
          <Pressable
            key={t.key}
            style={[styles.tab, tab === t.key && styles.tabActive]}
            onPress={() => setTab(t.key)}
          >
            <Text
              style={[
                styles.tabLabel,
                { color: tab === t.key ? colors.text : colors.neutral400 },
              ]}
            >
              {t.label}
            </Text>
          </Pressable>
        ))}
      </View>

      <ScrollView
        style={{ flex: 1 }}
        contentContainerStyle={styles.content}
        showsVerticalScrollIndicator={false}
      >
        {tab === "over" && <OverviewTab detail={detail} />}
        {tab === "files" && <FilesTab detail={detail} />}
        {tab === "peers" && <PeersTab detail={detail} />}
        {tab === "limits" && <LimitsTab infoHash={detail.infoHash} />}
      </ScrollView>
    </View>
  );
}

const styles = StyleSheet.create({
  header: {
    flexDirection: "row",
    alignItems: "center",
    gap: 6,
    paddingHorizontal: 12,
    paddingTop: 6,
    paddingBottom: 4,
  },
  headerName: {
    flex: 1,
    minWidth: 0,
    fontSize: 13.5,
    fontFamily: font.medium,
    color: colors.text,
  },
  tabBar: {
    flexDirection: "row",
    paddingHorizontal: 14,
    borderBottomWidth: 1,
    borderBottomColor: colors.neutral800,
  },
  tab: {
    flex: 1,
    paddingTop: 11,
    paddingBottom: 9,
    alignItems: "center",
    borderBottomWidth: 2,
    borderBottomColor: "transparent",
    marginBottom: -1,
  },
  tabActive: { borderBottomColor: colors.accent },
  tabLabel: { fontSize: 12.5, fontFamily: font.medium },
  content: { paddingHorizontal: 18, paddingTop: 16, paddingBottom: 30 },
  overviewRates: { flexDirection: "row", gap: 28, marginBottom: 16 },
  rateLabel: {
    fontSize: 10.5,
    fontFamily: font.medium,
    letterSpacing: 0.84,
    color: colors.neutral400,
  },
  rateValue: { fontSize: 22, fontFamily: font.medium, lineHeight: 27 },
  pieceCard: {
    padding: 14,
    borderRadius: 12,
    backgroundColor: colors.neutral900,
    borderWidth: 1,
    borderColor: colors.neutral800,
  },
  pieceHeader: {
    flexDirection: "row",
    justifyContent: "space-between",
    marginBottom: 10,
  },
  pieceHeaderText: {
    fontSize: 11,
    fontFamily: font.medium,
    letterSpacing: 0.66,
    color: colors.neutral400,
  },
  statRow: {
    flexDirection: "row",
    justifyContent: "space-between",
    gap: 16,
    paddingVertical: 9,
    borderBottomWidth: 1,
    borderBottomColor: colors.neutral800,
  },
  statKey: { fontSize: 12, fontFamily: font.regular, color: colors.neutral400 },
  statValue: {
    flex: 1,
    minWidth: 0,
    textAlign: "right",
    fontSize: 12,
    fontFamily: font.mono,
    color: colors.neutral200,
  },
  filesSummary: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "baseline",
    marginBottom: 4,
  },
  filesSummaryText: {
    fontSize: 12,
    fontFamily: font.medium,
    color: colors.neutral300,
  },
  filesSummarySize: {
    fontSize: 11.5,
    fontFamily: font.mono,
    color: colors.neutral400,
  },
  fileRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: 12,
    paddingVertical: 11,
    borderBottomWidth: 1,
    borderBottomColor: colors.neutral800,
  },
  checkbox: {
    width: 20,
    height: 20,
    borderRadius: 6,
    borderWidth: 1.5,
    alignItems: "center",
    justifyContent: "center",
  },
  fileName: {
    flex: 1,
    minWidth: 0,
    fontSize: 12.5,
    fontFamily: font.regular,
  },
  fileSize: { fontSize: 11, fontFamily: font.mono, color: colors.neutral400 },
  footnote: {
    marginTop: 12,
    fontSize: 11,
    fontFamily: font.regular,
    color: colors.neutral500,
  },
  waitingText: {
    fontSize: 12,
    fontFamily: font.regular,
    color: colors.neutral400,
  },
  peerRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: 11,
    paddingVertical: 10,
    borderBottomWidth: 1,
    borderBottomColor: colors.neutral800,
  },
  peerChip: {
    width: 30,
    height: 22,
    borderRadius: 4,
    backgroundColor: colors.neutral800,
    alignItems: "center",
    justifyContent: "center",
  },
  peerChipText: {
    fontSize: 9.5,
    fontFamily: font.mono,
    fontWeight: "600",
    color: colors.neutral300,
  },
  peerAddrRow: { flexDirection: "row", alignItems: "center", gap: 6 },
  peerAddr: {
    fontSize: 12,
    fontFamily: font.mono,
    fontWeight: "500",
    color: colors.neutral200,
  },
  peerClient: {
    fontSize: 10.5,
    fontFamily: font.regular,
    color: colors.neutral400,
  },
  peerDown: {
    fontSize: 11,
    fontFamily: font.mono,
    fontWeight: "500",
    color: colors.accent300,
  },
  peerUp: {
    fontSize: 11,
    fontFamily: font.mono,
    fontWeight: "500",
    color: colors.neutral400,
  },
});
