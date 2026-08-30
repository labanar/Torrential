import { useEffect, useMemo, useState } from "react";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { FontAwesomeIcon } from "@fortawesome/react-fontawesome";
import { faFileArrowUp, faFolder, faMagnet } from "@fortawesome/free-solid-svg-icons";
import {
  addMagnetLink,
  addTorrentFromUrl,
  previewTorrentFromUrl,
  TorrentPreviewApiModel,
} from "../../services/api";

type AddMode = "magnet" | "file" | "url";

interface AddTorrentModalProps {
  open: boolean;
  onClose: () => void;
  /** Hands off to the existing .torrent flow: file picker + per-file preview modal. */
  onPickFile: () => void;
}

/**
 * Three-mode add dialog (magnet / .torrent file / URL), mirroring the mobile AddSheet.
 * Magnet mode shows a lightweight dn=-based preview and adds via /torrents/add-magnet;
 * the torrent then appears immediately in the FetchingMetadata state and fills in
 * when its metadata arrives.
 */
export function AddTorrentModal({ open, onClose, onPickFile }: AddTorrentModalProps) {
  const [mode, setMode] = useState<AddMode>("magnet");
  const [input, setInput] = useState("");
  const [urlPreview, setUrlPreview] = useState<TorrentPreviewApiModel | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [downloadPath, setDownloadPath] = useState<string | null>(null);

  useEffect(() => {
    if (!open) return;
    fetch(`${import.meta.env.VITE_API_BASE_URL}/settings/file`)
      .then((res) => res.json())
      .then((json) => setDownloadPath(json.data?.downloadPath ?? null))
      .catch(() => setDownloadPath(null));
  }, [open]);

  const reset = () => {
    setMode("magnet");
    setInput("");
    setUrlPreview(null);
    setBusy(false);
    setError(null);
  };

  const close = () => {
    reset();
    onClose();
  };

  const switchMode = (m: AddMode) => {
    setMode(m);
    setInput("");
    setUrlPreview(null);
    setError(null);
  };

  const magnetName = useMemo(() => {
    const m = /dn=([^&]+)/.exec(input);
    if (!m) return null;
    try {
      return decodeURIComponent(m[1].replace(/\+/g, " "));
    } catch {
      return null;
    }
  }, [input]);

  const isMagnetShaped = input.trim().toLowerCase().startsWith("magnet:?");

  const previewUrl = async () => {
    if (!/^https?:\/\/.+\..+/.test(input.trim())) return;
    try {
      setBusy(true);
      setError(null);
      setUrlPreview(await previewTorrentFromUrl(input.trim()));
    } catch {
      setError("Could not fetch a torrent from that URL.");
      setUrlPreview(null);
    } finally {
      setBusy(false);
    }
  };

  const canAdd =
    !busy &&
    ((mode === "magnet" && isMagnetShaped) || (mode === "url" && urlPreview !== null));

  const doAdd = async () => {
    try {
      setBusy(true);
      setError(null);
      if (mode === "magnet") {
        await addMagnetLink(input.trim());
      } else if (mode === "url") {
        await addTorrentFromUrl(input.trim());
      }
      close();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to add torrent.");
      setBusy(false);
    }
  };

  return (
    <Dialog open={open} onOpenChange={(nextOpen) => !nextOpen && close()}>
      <DialogContent className="max-w-xl">
        <DialogHeader>
          <DialogTitle>Add torrent</DialogTitle>
          <DialogDescription>
            Paste a magnet link, pick a .torrent file, or fetch one from a URL.
          </DialogDescription>
        </DialogHeader>

        <Tabs value={mode} onValueChange={(value) => switchMode(value as AddMode)}>
          <TabsList className="w-full">
            <TabsTrigger className="flex-1" value="magnet">
              Magnet
            </TabsTrigger>
            <TabsTrigger className="flex-1" value="file">
              .torrent file
            </TabsTrigger>
            <TabsTrigger className="flex-1" value="url">
              URL
            </TabsTrigger>
          </TabsList>

          <TabsContent value="magnet" className="mt-4 space-y-3">
            <textarea
              className="flex min-h-20 w-full rounded-md border border-input bg-transparent px-3 py-2 text-sm shadow-sm transition-colors placeholder:text-muted-foreground focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
              placeholder="magnet:?xt=urn:btih:…"
              aria-label="Magnet link"
              value={input}
              onChange={(e) => setInput(e.target.value)}
              autoCapitalize="none"
              autoCorrect="off"
              spellCheck={false}
            />
            {isMagnetShaped && (
              <PreviewCard
                icon={<FontAwesomeIcon icon={faMagnet} className="text-emerald-500" />}
                name={magnetName ?? "Unnamed torrent"}
                meta="Magnet link — name and files appear once metadata arrives"
                path={downloadPath}
              />
            )}
          </TabsContent>

          <TabsContent value="file" className="mt-4 space-y-3">
            <Button
              variant="secondary"
              className="w-full"
              type="button"
              onClick={() => {
                close();
                onPickFile();
              }}
            >
              <FontAwesomeIcon icon={faFileArrowUp} className="mr-2" />
              Choose .torrent file
            </Button>
            <p className="text-xs text-muted-foreground">
              You'll be able to pick which files to download before adding.
            </p>
          </TabsContent>

          <TabsContent value="url" className="mt-4 space-y-3">
            <Input
              placeholder="https://example.com/file.torrent"
              aria-label="Torrent URL"
              value={input}
              onChange={(e) => setInput(e.target.value)}
              onBlur={previewUrl}
              onKeyDown={(e) => {
                if (e.key === "Enter") previewUrl();
              }}
              autoCapitalize="none"
              autoCorrect="off"
              spellCheck={false}
            />
            {urlPreview && (
              <PreviewCard
                icon={<FontAwesomeIcon icon={faFileArrowUp} className="text-emerald-500" />}
                name={urlPreview.name}
                meta={`${prettyBytes(urlPreview.totalSizeBytes)} · ${urlPreview.files.length} ${
                  urlPreview.files.length === 1 ? "file" : "files"
                }`}
                path={downloadPath}
              />
            )}
          </TabsContent>
        </Tabs>

        {error && <p className="text-sm text-destructive">{error}</p>}

        {mode !== "file" && (
          <DialogFooter>
            <Button variant="secondary" type="button" onClick={close}>
              Cancel
            </Button>
            <Button type="button" disabled={!canAdd} loading={busy} onClick={doAdd}>
              Add torrent
            </Button>
          </DialogFooter>
        )}
      </DialogContent>
    </Dialog>
  );
}

function PreviewCard({
  icon,
  name,
  meta,
  path,
}: {
  icon: React.ReactNode;
  name: string;
  meta: string;
  path: string | null;
}) {
  return (
    <div className="space-y-1 rounded-md border bg-muted/30 p-3">
      <div className="flex items-center gap-2">
        {icon}
        <p className="truncate text-sm font-medium">{name}</p>
      </div>
      <p className="text-xs text-muted-foreground">{meta}</p>
      {path && (
        <p className="flex items-center gap-1 text-xs text-muted-foreground">
          <FontAwesomeIcon icon={faFolder} /> {path}
        </p>
      )}
    </div>
  );
}

function prettyBytes(bytes: number) {
  const sizes = ["B", "KB", "MB", "GB", "TB"];
  if (bytes === 0) return "0 B";
  const i = Math.floor(Math.log(bytes) / Math.log(1024));
  if (i === 0) return bytes + " " + sizes[i];
  return (bytes / Math.pow(1024, i)).toFixed(2) + " " + sizes[i];
}
