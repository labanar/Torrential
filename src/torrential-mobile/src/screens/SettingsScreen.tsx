import React, { useEffect, useState } from "react";
import {
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  View,
} from "react-native";
import { CaretLeft, Shuffle } from "phosphor-react-native";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  fetchConnectionSettings,
  fetchFileSettings,
  fetchSeedSettings,
  fetchTcpSettings,
  saveConnectionSettings,
  saveFileSettings,
  saveSeedSettings,
  saveTcpSettings,
} from "../api/client";
import {
  ConnectionSettings,
  FileSettings,
  SeedSettings,
  TcpListenerSettings,
} from "../api/types";
import { colors, font } from "../theme";
import { IconButton } from "../components/IconButton";
import { StepperRow } from "../components/Stepper";
import { Toggle } from "../components/Toggle";

// Global speed limits have no backend endpoint yet (design handoff notes the
// gap) — session-local so the surface matches the design.
let localSpeed = { dlLimit: 0, ulLimit: 0 };

function Kicker({ label }: { label: string }) {
  return <Text style={styles.kicker}>{label.toUpperCase()}</Text>;
}

export function SettingsScreen({ onBack }: { onBack: () => void }) {
  const queryClient = useQueryClient();

  const tcp = useQuery({ queryKey: ["settings-tcp"], queryFn: fetchTcpSettings });
  const conn = useQuery({
    queryKey: ["settings-connection"],
    queryFn: fetchConnectionSettings,
  });
  const files = useQuery({
    queryKey: ["settings-file"],
    queryFn: fetchFileSettings,
  });
  const seed = useQuery({
    queryKey: ["settings-seed"],
    queryFn: fetchSeedSettings,
  });

  const [speed, setSpeed] = useState(localSpeed);
  useEffect(() => {
    localSpeed = speed;
  }, [speed]);

  const tcpMutation = useMutation({
    mutationFn: saveTcpSettings,
    onMutate: async (next: TcpListenerSettings) => {
      queryClient.setQueryData(["settings-tcp"], next);
    },
    onSettled: () =>
      queryClient.invalidateQueries({ queryKey: ["settings-tcp"] }),
  });
  const connMutation = useMutation({
    mutationFn: saveConnectionSettings,
    onMutate: async (next: ConnectionSettings) => {
      queryClient.setQueryData(["settings-connection"], next);
    },
    onSettled: () =>
      queryClient.invalidateQueries({ queryKey: ["settings-connection"] }),
  });
  const fileMutation = useMutation({
    mutationFn: saveFileSettings,
    onMutate: async (next: FileSettings) => {
      queryClient.setQueryData(["settings-file"], next);
    },
    onSettled: () =>
      queryClient.invalidateQueries({ queryKey: ["settings-file"] }),
  });
  const seedMutation = useMutation({
    mutationFn: saveSeedSettings,
    onMutate: async (next: SeedSettings) => {
      queryClient.setQueryData(["settings-seed"], next);
    },
    onSettled: () =>
      queryClient.invalidateQueries({ queryKey: ["settings-seed"] }),
  });

  const [portText, setPortText] = useState<string | null>(null);
  const [downloadPathText, setDownloadPathText] = useState<string | null>(null);
  const [completedPathText, setCompletedPathText] = useState<string | null>(
    null
  );

  const fmtSpeed = (v: number) => (v === 0 ? "∞ unlimited" : `${v} MB/s`);
  const stepConn = (patch: Partial<ConnectionSettings>) => {
    if (!conn.data) return;
    connMutation.mutate({ ...conn.data, ...patch });
  };

  const commitPort = () => {
    if (!tcp.data || portText === null) return;
    const parsed = Math.max(0, Math.min(65535, parseInt(portText, 10) || 0));
    setPortText(null);
    tcpMutation.mutate({ ...tcp.data, port: parsed });
  };

  const commitPaths = () => {
    if (!files.data) return;
    const next: FileSettings = {
      downloadPath: downloadPathText ?? files.data.downloadPath,
      completedPath: completedPathText ?? files.data.completedPath,
    };
    setDownloadPathText(null);
    setCompletedPathText(null);
    fileMutation.mutate(next);
  };

  return (
    <View style={{ flex: 1 }}>
      <View style={styles.header}>
        <IconButton onPress={onBack} accessibilityLabel="Back">
          <CaretLeft size={19} color={colors.text} />
        </IconButton>
        <Text style={styles.headerTitle}>Settings</Text>
      </View>

      <ScrollView
        style={{ flex: 1 }}
        contentContainerStyle={styles.content}
        showsVerticalScrollIndicator={false}
      >
        <Kicker label="Speed" />
        <StepperRow
          label="Global download limit"
          hint="all torrents combined"
          value={fmtSpeed(speed.dlLimit)}
          valueWidth={92}
          onDecrement={() =>
            setSpeed((s) => ({ ...s, dlLimit: Math.max(0, s.dlLimit - 1) }))
          }
          onIncrement={() =>
            setSpeed((s) => ({ ...s, dlLimit: Math.min(999, s.dlLimit + 1) }))
          }
        />
        <StepperRow
          label="Global upload limit"
          hint="all torrents combined"
          value={fmtSpeed(speed.ulLimit)}
          valueWidth={92}
          onDecrement={() =>
            setSpeed((s) => ({ ...s, ulLimit: Math.max(0, s.ulLimit - 1) }))
          }
          onIncrement={() =>
            setSpeed((s) => ({ ...s, ulLimit: Math.min(999, s.ulLimit + 1) }))
          }
        />

        <Kicker label="Connections" />
        <StepperRow
          label="Global max connections"
          hint="across all torrents"
          value={String(conn.data?.maxConnectionsGlobal ?? "—")}
          valueWidth={64}
          onDecrement={() =>
            stepConn({
              maxConnectionsGlobal: Math.max(
                10,
                (conn.data?.maxConnectionsGlobal ?? 200) - 10
              ),
            })
          }
          onIncrement={() =>
            stepConn({
              maxConnectionsGlobal: Math.min(
                2000,
                (conn.data?.maxConnectionsGlobal ?? 200) + 10
              ),
            })
          }
        />
        <StepperRow
          label="Max per torrent"
          hint="default for new torrents"
          value={String(conn.data?.maxConnectionsPerTorrent ?? "—")}
          valueWidth={64}
          onDecrement={() =>
            stepConn({
              maxConnectionsPerTorrent: Math.max(
                5,
                (conn.data?.maxConnectionsPerTorrent ?? 50) - 5
              ),
            })
          }
          onIncrement={() =>
            stepConn({
              maxConnectionsPerTorrent: Math.min(
                500,
                (conn.data?.maxConnectionsPerTorrent ?? 50) + 5
              ),
            })
          }
        />
        <StepperRow
          label="Half-open connections"
          hint="simultaneous connection attempts"
          value={String(conn.data?.maxHalfOpenConnections ?? "—")}
          valueWidth={64}
          onDecrement={() =>
            stepConn({
              maxHalfOpenConnections: Math.max(
                5,
                (conn.data?.maxHalfOpenConnections ?? 50) - 5
              ),
            })
          }
          onIncrement={() =>
            stepConn({
              maxHalfOpenConnections: Math.min(
                500,
                (conn.data?.maxHalfOpenConnections ?? 50) + 5
              ),
            })
          }
        />

        <Kicker label="Network" />
        <View style={styles.row}>
          <View style={{ flex: 1 }}>
            <Text style={styles.rowLabel}>Incoming connections</Text>
            <Text style={styles.rowHint}>TCP listener</Text>
          </View>
          <Toggle
            value={tcp.data?.enabled ?? false}
            accessibilityLabel="Incoming connections"
            onToggle={() =>
              tcp.data &&
              tcpMutation.mutate({ ...tcp.data, enabled: !tcp.data.enabled })
            }
          />
        </View>
        <View style={styles.row}>
          <View style={{ flex: 1 }}>
            <Text style={styles.rowLabel}>Listening port</Text>
            <Text style={styles.rowHint}>1–65535</Text>
          </View>
          <View style={{ flexDirection: "row", alignItems: "center", gap: 8 }}>
            <TextInput
              style={styles.portInput}
              value={portText ?? String(tcp.data?.port ?? "")}
              onChangeText={setPortText}
              onEndEditing={commitPort}
              keyboardType="number-pad"
              returnKeyType="done"
            />
            <IconButton
              accessibilityLabel="Random port"
              onPress={() =>
                tcp.data &&
                tcpMutation.mutate({
                  ...tcp.data,
                  port: 49152 + Math.floor(Math.random() * (65535 - 49152 + 1)),
                })
              }
            >
              <Shuffle size={17} color={colors.text} />
            </IconButton>
          </View>
        </View>

        <Kicker label="Directories" />
        <View style={styles.pathRow}>
          <Text style={styles.rowLabel}>Default download directory</Text>
          <TextInput
            style={styles.pathInput}
            value={downloadPathText ?? files.data?.downloadPath ?? ""}
            onChangeText={setDownloadPathText}
            onEndEditing={commitPaths}
            autoCapitalize="none"
            autoCorrect={false}
          />
        </View>
        <View style={styles.pathRow}>
          <Text style={styles.rowLabel}>Completed directory</Text>
          <Text style={styles.rowHint}>Finished torrents are moved here</Text>
          <TextInput
            style={styles.pathInput}
            value={completedPathText ?? files.data?.completedPath ?? ""}
            onChangeText={setCompletedPathText}
            onEndEditing={commitPaths}
            autoCapitalize="none"
            autoCorrect={false}
          />
        </View>

        <Kicker label="Seeding" />
        <StepperRow
          label="Default seed time"
          hint="after download completes"
          value={
            seed.data ? `${seed.data.desiredSeedTimeDays} days` : "—"
          }
          valueWidth={64}
          onDecrement={() =>
            seed.data &&
            seedMutation.mutate({
              desiredSeedTimeDays: Math.max(
                0,
                seed.data.desiredSeedTimeDays - 1
              ),
            })
          }
          onIncrement={() =>
            seed.data &&
            seedMutation.mutate({
              desiredSeedTimeDays: Math.min(
                365,
                seed.data.desiredSeedTimeDays + 1
              ),
            })
          }
        />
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
  headerTitle: { fontSize: 16, fontFamily: font.medium, color: colors.text },
  content: { paddingHorizontal: 20, paddingTop: 6, paddingBottom: 30 },
  kicker: {
    marginTop: 22,
    marginBottom: 2,
    fontSize: 10.5,
    fontFamily: font.semibold,
    letterSpacing: 0.95,
    color: colors.neutral400,
  },
  row: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    gap: 10,
    paddingVertical: 11,
    borderBottomWidth: 1,
    borderBottomColor: colors.neutral800,
  },
  rowLabel: { fontSize: 13, fontFamily: font.medium, color: colors.text },
  rowHint: {
    fontSize: 11,
    fontFamily: font.regular,
    color: colors.neutral400,
    marginTop: 1,
  },
  portInput: {
    width: 80,
    minHeight: 36,
    textAlign: "center",
    fontFamily: font.mono,
    fontSize: 14,
    color: colors.text,
    backgroundColor: colors.surface,
    borderWidth: 1,
    borderColor: "rgba(244,246,249,0.16)",
    borderRadius: 8,
    paddingVertical: 6,
    paddingHorizontal: 10,
  },
  pathRow: {
    paddingVertical: 11,
    borderBottomWidth: 1,
    borderBottomColor: colors.neutral800,
    gap: 7,
  },
  pathInput: {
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
});
