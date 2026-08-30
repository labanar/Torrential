import React from "react";
import {
  FlatList,
  Pressable,
  StyleSheet,
  Text,
  View,
} from "react-native";
import { LinearGradient } from "expo-linear-gradient";
import {
  ArrowDown,
  ArrowUp,
  GearSix,
  Pause,
  Play,
  Plus,
  Users,
} from "phosphor-react-native";
import { TorrentSummaryVm } from "../api/types";
import { formatBytes, formatEta, formatPct, formatRate } from "../format";
import { statusInfo } from "../status";
import { colors, font } from "../theme";
import { IconButton } from "../components/IconButton";
import { ProgressBar } from "../components/ProgressBar";
import { Sparkline } from "../components/Sparkline";
import { Tag } from "../components/Tag";

function StatPill({ label, highlight }: { label: string; highlight?: boolean }) {
  return (
    <View
      style={[
        styles.pill,
        highlight && { backgroundColor: "rgba(34,197,94,0.14)" },
      ]}
    >
      <Text
        style={[
          styles.pillText,
          highlight && { color: colors.accent200 },
        ]}
      >
        {label}
      </Text>
    </View>
  );
}

function TorrentCard({
  torrent,
  onOpen,
  onToggle,
}: {
  torrent: TorrentSummaryVm;
  onOpen: () => void;
  onToggle: () => void;
}) {
  const info = statusInfo(torrent.status, torrent.progress);
  const eta = formatEta(
    torrent.totalSizeBytes,
    torrent.progress,
    torrent.downloadRate,
    info.ui === "downloading"
  );
  const peerCount = info.ui === "stopped" ? 0 : torrent.peers.length;
  return (
    <Pressable
      onPress={onOpen}
      style={({ pressed }) => [
        styles.card,
        pressed && { borderColor: colors.neutral600 },
      ]}
    >
      <View style={styles.cardHeader}>
        <Text style={styles.cardName} numberOfLines={1}>
          {torrent.name}
        </Text>
        <Tag label={info.label} variant={info.tag} />
      </View>
      <View style={styles.cardBar}>
        <ProgressBar
          progress={torrent.progress}
          glowing={info.ui === "downloading"}
        />
      </View>
      <View style={styles.cardMetaRow}>
        {info.ui === "fetching" ? (
          <Text style={styles.cardMeta}>
            Fetching metadata from peers — size and files appear once it
            arrives
          </Text>
        ) : (
          <>
            <Text style={styles.cardMeta}>
              {formatPct(torrent.progress)} ·{" "}
              {formatBytes(torrent.totalSizeBytes * torrent.progress)} of{" "}
              {formatBytes(torrent.totalSizeBytes)}
            </Text>
            <Text style={styles.cardMeta}>{eta}</Text>
          </>
        )}
      </View>
      <View style={styles.cardStatsRow}>
        <Text style={styles.rateDown}>↓ {formatRate(torrent.downloadRate)}</Text>
        <Text style={styles.rateUp}>↑ {formatRate(torrent.uploadRate)}</Text>
        <View style={styles.peerCount}>
          <Users size={13} color={colors.neutral400} />
          <Text style={styles.cardMeta}> {peerCount}</Text>
        </View>
        <View style={{ flex: 1 }} />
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
      </View>
    </Pressable>
  );
}

export function HomeScreen({
  torrents,
  dlHist,
  ulHist,
  onOpenTorrent,
  onToggleTorrent,
  onOpenSettings,
  onOpenAdd,
}: {
  torrents: TorrentSummaryVm[];
  dlHist: number[];
  ulHist: number[];
  onOpenTorrent: (infoHash: string) => void;
  onToggleTorrent: (torrent: TorrentSummaryVm) => void;
  onOpenSettings: () => void;
  onOpenAdd: () => void;
}) {
  const globalDl = torrents.reduce((a, t) => a + t.downloadRate, 0);
  const globalUl = torrents.reduce((a, t) => a + t.uploadRate, 0);
  const active = torrents.filter(
    (t) => statusInfo(t.status, t.progress).ui !== "stopped"
  );
  const allPeers = active.flatMap((t) => t.peers);
  const seeds = allPeers.filter((p) => p.isSeed).length;

  return (
    <View style={styles.root}>
      <View style={styles.titleRow}>
        <Text style={styles.title}>Torrential</Text>
        <IconButton onPress={onOpenSettings} accessibilityLabel="Settings">
          <GearSix size={20} color={colors.text} />
        </IconButton>
      </View>

      <View style={styles.panelWrap}>
        <LinearGradient
          colors={[colors.neutral900, "rgba(20,22,27,0)"]}
          style={styles.panel}
        >
          <View style={styles.ratesRow}>
            <View>
              <View style={styles.rateLabelRow}>
                <ArrowDown size={11} color={colors.accent} weight="bold" />
                <Text style={styles.rateLabel}> DOWN</Text>
              </View>
              <Text style={styles.rateValueDown}>{formatRate(globalDl)}</Text>
            </View>
            <View>
              <View style={styles.rateLabelRow}>
                <ArrowUp size={11} color={colors.neutral400} weight="bold" />
                <Text style={styles.rateLabel}> UP</Text>
              </View>
              <Text style={styles.rateValueUp}>{formatRate(globalUl)}</Text>
            </View>
          </View>
          <View style={{ marginTop: 8 }}>
            <Sparkline dlHist={dlHist} ulHist={ulHist} />
          </View>
          <View style={styles.pillRow}>
            <StatPill label={`${active.length} active`} />
            <StatPill label={`${allPeers.length} peers`} />
            <StatPill label={`${seeds} seeds`} highlight />
            <StatPill label={`${allPeers.length - seeds} leechers`} />
          </View>
        </LinearGradient>
      </View>

      <FlatList
        data={torrents}
        keyExtractor={(t) => t.infoHash}
        contentContainerStyle={styles.list}
        ItemSeparatorComponent={() => <View style={{ height: 10 }} />}
        renderItem={({ item }) => (
          <TorrentCard
            torrent={item}
            onOpen={() => onOpenTorrent(item.infoHash)}
            onToggle={() => onToggleTorrent(item)}
          />
        )}
        ListEmptyComponent={
          <Text style={styles.empty}>
            No torrents yet — tap + to add one.
          </Text>
        }
      />

      <Pressable
        onPress={onOpenAdd}
        accessibilityRole="button"
        accessibilityLabel="Add torrent"
        style={({ pressed }) => [styles.fab, pressed && styles.fabPressed]}
      >
        <Plus size={24} color={colors.accent200} />
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  root: { flex: 1 },
  titleRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingHorizontal: 20,
    paddingTop: 6,
    paddingBottom: 2,
  },
  title: {
    fontSize: 22,
    fontFamily: font.medium,
    letterSpacing: -0.44,
    color: colors.text,
  },
  panelWrap: {
    marginHorizontal: 16,
    marginTop: 10,
    marginBottom: 2,
    borderRadius: 14,
    borderWidth: 1,
    borderColor: colors.neutral800,
    overflow: "hidden",
  },
  panel: { paddingHorizontal: 16, paddingTop: 14, paddingBottom: 12 },
  ratesRow: { flexDirection: "row", gap: 28 },
  rateLabelRow: { flexDirection: "row", alignItems: "center" },
  rateLabel: {
    fontSize: 10.5,
    fontFamily: font.medium,
    letterSpacing: 0.84,
    color: colors.neutral400,
  },
  rateValueDown: {
    fontSize: 24,
    fontFamily: font.medium,
    color: colors.text,
    lineHeight: 29,
  },
  rateValueUp: {
    fontSize: 24,
    fontFamily: font.medium,
    color: colors.neutral300,
    lineHeight: 29,
  },
  pillRow: { flexDirection: "row", gap: 8, marginTop: 10, flexWrap: "wrap" },
  pill: {
    backgroundColor: colors.neutral800,
    paddingHorizontal: 10,
    paddingVertical: 3,
    borderRadius: 99,
  },
  pillText: {
    fontSize: 11,
    fontFamily: font.medium,
    color: colors.neutral300,
  },
  list: { paddingHorizontal: 16, paddingTop: 12, paddingBottom: 100 },
  empty: {
    color: colors.neutral500,
    fontFamily: font.regular,
    fontSize: 13,
    textAlign: "center",
    marginTop: 40,
  },
  card: {
    paddingTop: 13,
    paddingHorizontal: 14,
    paddingBottom: 11,
    borderRadius: 12,
    backgroundColor: colors.neutral900,
    borderWidth: 1,
    borderColor: colors.neutral800,
  },
  cardHeader: { flexDirection: "row", alignItems: "center", gap: 10 },
  cardName: {
    flex: 1,
    minWidth: 0,
    fontSize: 13.5,
    fontFamily: font.medium,
    color: colors.text,
  },
  cardBar: { marginTop: 10, marginBottom: 7 },
  cardMetaRow: { flexDirection: "row", justifyContent: "space-between" },
  cardMeta: {
    fontSize: 11.5,
    fontFamily: font.regular,
    color: colors.neutral400,
  },
  cardStatsRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: 14,
    marginTop: 7,
  },
  rateDown: {
    fontSize: 11.5,
    fontFamily: font.mono,
    fontWeight: "500",
    color: colors.accent300,
  },
  rateUp: {
    fontSize: 11.5,
    fontFamily: font.mono,
    fontWeight: "500",
    color: colors.neutral400,
  },
  peerCount: { flexDirection: "row", alignItems: "center" },
  fab: {
    position: "absolute",
    right: 20,
    bottom: 26,
    width: 56,
    height: 56,
    borderRadius: 28,
    borderWidth: 1,
    borderColor: colors.accent,
    backgroundColor: "#0d2418",
    alignItems: "center",
    justifyContent: "center",
    shadowColor: colors.accent,
    shadowOpacity: 0.5,
    shadowRadius: 13,
    shadowOffset: { width: 0, height: 0 },
    elevation: 8,
  },
  fabPressed: { backgroundColor: "#0f3720" },
});
