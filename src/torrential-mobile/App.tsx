import React, { useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { StatusBar } from "expo-status-bar";
import {
  SafeAreaProvider,
  SafeAreaView,
} from "react-native-safe-area-context";
import {
  QueryClient,
  QueryClientProvider,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import {
  useFonts,
  Inter_400Regular,
  Inter_500Medium,
  Inter_600SemiBold,
} from "@expo-google-fonts/inter";
import {
  deleteTorrent,
  fetchTorrentDetail,
  fetchTorrents,
  startTorrent,
  stopTorrent,
} from "./src/api/client";
import { TorrentSummaryVm } from "./src/api/types";
import { useRateHistory } from "./src/hooks/useRateHistory";
import { statusInfo } from "./src/status";
import { colors, font } from "./src/theme";
import { AddSheet } from "./src/screens/AddSheet";
import { DetailScreen } from "./src/screens/DetailScreen";
import { HomeScreen } from "./src/screens/HomeScreen";
import { RemoveDialog } from "./src/screens/RemoveDialog";
import { SettingsScreen } from "./src/screens/SettingsScreen";

const queryClient = new QueryClient({
  defaultOptions: {
    queries: { retry: 1, refetchOnWindowFocus: false },
  },
});

type Screen =
  | { name: "home" }
  | { name: "detail"; infoHash: string }
  | { name: "settings" };

function Root() {
  const [screen, setScreen] = useState<Screen>({ name: "home" });
  const [addOpen, setAddOpen] = useState(false);
  const [removeFor, setRemoveFor] = useState<string | null>(null);
  const client = useQueryClient();

  const torrents = useQuery({
    queryKey: ["torrents"],
    queryFn: fetchTorrents,
    refetchInterval: 1000,
  });

  const detailHash = screen.name === "detail" ? screen.infoHash : null;
  const detail = useQuery({
    queryKey: ["torrent-detail", detailHash],
    queryFn: () => fetchTorrentDetail(detailHash!),
    enabled: detailHash !== null,
    refetchInterval: 1000,
  });

  const list = torrents.data ?? [];
  const globalDl = list.reduce((a, t) => a + t.downloadRate, 0);
  const globalUl = list.reduce((a, t) => a + t.uploadRate, 0);
  const { dl: dlHist, ul: ulHist } = useRateHistory(globalDl, globalUl);

  const toggleMutation = useMutation({
    mutationFn: async (t: { infoHash: string; active: boolean }) =>
      t.active ? stopTorrent(t.infoHash) : startTorrent(t.infoHash),
    onSettled: () => {
      client.invalidateQueries({ queryKey: ["torrents"] });
      client.invalidateQueries({ queryKey: ["torrent-detail"] });
    },
  });

  const removeMutation = useMutation({
    mutationFn: (args: { infoHash: string; deleteFiles: boolean }) =>
      deleteTorrent(args.infoHash, args.deleteFiles),
    onSettled: () => {
      client.invalidateQueries({ queryKey: ["torrents"] });
    },
  });

  const toggleTorrent = (t: TorrentSummaryVm) => {
    const info = statusInfo(t.status, t.progress);
    toggleMutation.mutate({ infoHash: t.infoHash, active: info.active });
  };

  const removeTarget = removeFor
    ? list.find((t) => t.infoHash === removeFor) ??
      (detail.data && detail.data.infoHash === removeFor
        ? {
            name: detail.data.name,
            bytesDownloaded: detail.data.bytesDownloaded,
          }
        : null)
    : null;

  const doRemove = (deleteFiles: boolean) => {
    if (!removeFor) return;
    removeMutation.mutate({ infoHash: removeFor, deleteFiles });
    setRemoveFor(null);
    setScreen({ name: "home" });
  };

  return (
    <View style={styles.root}>
      {screen.name === "home" && (
        <HomeScreen
          torrents={list}
          dlHist={dlHist}
          ulHist={ulHist}
          onOpenTorrent={(infoHash) => setScreen({ name: "detail", infoHash })}
          onToggleTorrent={toggleTorrent}
          onOpenSettings={() => setScreen({ name: "settings" })}
          onOpenAdd={() => setAddOpen(true)}
        />
      )}

      {screen.name === "detail" &&
        (detail.data ? (
          <DetailScreen
            detail={detail.data}
            onBack={() => setScreen({ name: "home" })}
            onToggle={() => {
              const info = statusInfo(detail.data.status, detail.data.progress);
              toggleMutation.mutate({
                infoHash: detail.data.infoHash,
                active: info.active,
              });
            }}
            onRemove={() => setRemoveFor(detail.data.infoHash)}
          />
        ) : (
          <View style={styles.loading}>
            <Text style={styles.loadingText}>
              {detail.isError ? "Couldn't load torrent." : "Loading…"}
            </Text>
          </View>
        ))}

      {screen.name === "settings" && (
        <SettingsScreen onBack={() => setScreen({ name: "home" })} />
      )}

      {addOpen && (
        <AddSheet
          onClose={() => setAddOpen(false)}
          onAdded={() => {
            setAddOpen(false);
            client.invalidateQueries({ queryKey: ["torrents"] });
          }}
        />
      )}

      {removeTarget && removeFor && (
        <RemoveDialog
          name={removeTarget.name}
          downloadedBytes={removeTarget.bytesDownloaded}
          onKeepFiles={() => doRemove(false)}
          onDeleteFiles={() => doRemove(true)}
          onCancel={() => setRemoveFor(null)}
        />
      )}
    </View>
  );
}

export default function App() {
  const [fontsLoaded] = useFonts({
    Inter_400Regular,
    Inter_500Medium,
    Inter_600SemiBold,
  });

  return (
    <SafeAreaProvider>
      <QueryClientProvider client={queryClient}>
        <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
          <StatusBar style="light" />
          {fontsLoaded ? <Root /> : <View style={styles.root} />}
        </SafeAreaView>
      </QueryClientProvider>
    </SafeAreaProvider>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.bg },
  root: { flex: 1, backgroundColor: colors.bg },
  loading: { flex: 1, alignItems: "center", justifyContent: "center" },
  loadingText: {
    color: colors.neutral400,
    fontFamily: font.regular,
    fontSize: 13,
  },
});
