#!/usr/bin/env python3
"""Loopback BitTorrent seeder + HTTP tracker for streaming end-to-end checks.

Generates (once) a small mkv (H.264 + AC3) and a .srt, builds a .torrent, then serves the
data to a downloader over 127.0.0.1 with a throttle so the download takes a while.

usage: seeder.py <workdir> [--rate KBPS] [--seconds N] [--port P] [--tracker-port P]
Writes <workdir>/Movie.2024.torrent and <workdir>/seeder.ready when listening.
"""
import argparse, hashlib, http.server, os, socket, struct, subprocess, sys, threading, time, urllib.parse

def bencode(o):
    if isinstance(o, int): return b"i%de" % o
    if isinstance(o, bytes): return b"%d:%s" % (len(o), o)
    if isinstance(o, str): return bencode(o.encode())
    if isinstance(o, list): return b"l" + b"".join(bencode(x) for x in o) + b"e"
    if isinstance(o, dict):
        return b"d" + b"".join(bencode(k) + bencode(o[k]) for k in sorted(o)) + b"e"
    raise TypeError(o)

ap = argparse.ArgumentParser()
ap.add_argument("workdir"); ap.add_argument("--rate", type=int, default=400)
ap.add_argument("--seconds", type=int, default=90)
ap.add_argument("--port", type=int, default=6881); ap.add_argument("--tracker-port", type=int, default=6969)
a = ap.parse_args()

root = os.path.join(a.workdir, "content", "Movie.2024")
os.makedirs(root, exist_ok=True)
mkv = os.path.join(root, "Movie.2024.mkv"); srt = os.path.join(root, "Movie.2024.en.srt")
if not os.path.exists(mkv):
    subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", f"testsrc2=size=320x240:rate=25:duration={a.seconds}",
        "-f", "lavfi", "-i", f"sine=frequency=440:duration={a.seconds}",
        "-c:v", "libx264", "-b:v", "700k", "-g", "50", "-pix_fmt", "yuv420p", "-c:a", "ac3", mkv], check=True)
    with open(srt, "w") as f:
        for i in range(0, a.seconds // 5):
            t0, t1 = i * 5, i * 5 + 3
            f.write(f"{i+1}\n00:{t0//60:02d}:{t0%60:02d},000 --> 00:{t1//60:02d}:{t1%60:02d},000\nLine {i+1}\n\n")

PL = 16384
files = [("Movie.2024.mkv", mkv), ("Movie.2024.en.srt", srt)]
data = b"".join(open(p, "rb").read() for _, p in files)
pieces = b"".join(hashlib.sha1(data[i:i+PL]).digest() for i in range(0, len(data), PL))
info = {"name": "Movie.2024", "piece length": PL, "pieces": pieces,
        "files": [{"length": os.path.getsize(p), "path": [n]} for n, p in files]}
ih = hashlib.sha1(bencode(info)).digest()
torrent = {"announce": f"http://127.0.0.1:{a.tracker_port}/announce", "info": info}
tpath = os.path.join(a.workdir, "Movie.2024.torrent")
open(tpath, "wb").write(bencode(torrent))
print("infohash", ih.hex(), "size", len(data), "pieces", len(pieces)//20, flush=True)
open(os.path.join(a.workdir, "infohash.txt"), "w").write(ih.hex())
npieces = len(pieces)//20

class Tracker(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        print("tracker announce", self.path[:60], flush=True)
        body = bencode({"interval": 30, "complete": 1, "incomplete": 0,
                        "peers": socket.inet_aton("127.0.0.1") + struct.pack(">H", a.port)})
        self.send_response(200); self.send_header("Content-Length", str(len(body))); self.end_headers()
        self.wfile.write(body)
    def log_message(self, *_): pass
th = http.server.ThreadingHTTPServer(("127.0.0.1", a.tracker_port), Tracker)
threading.Thread(target=th.serve_forever, daemon=True).start()

lock = threading.Lock(); next_free = [time.monotonic()]
def throttle(n):
    with lock:
        now = time.monotonic(); t = max(now, next_free[0]); next_free[0] = t + n / (a.rate * 1024)
    d = t - now
    if d > 0: time.sleep(d)

def recvn(s, n):
    b = b""
    while len(b) < n:
        c = s.recv(n - len(b))
        if not c: raise EOFError
        b += c
    return b

def serve(s):
    try:
        hs = recvn(s, 68)
        if hs[28:48] != ih: return
        s.sendall(b"\x13BitTorrent protocol" + b"\0"*8 + ih + b"-SD0001-" + os.urandom(12))
        bf = bytearray((npieces + 7)//8)
        for i in range(npieces): bf[i//8] |= 0x80 >> (i % 8)
        s.sendall(struct.pack(">IB", 1 + len(bf), 5) + bytes(bf))
        while True:
            ln = struct.unpack(">I", recvn(s, 4))[0]
            if ln == 0: continue
            msg = recvn(s, ln); mid = msg[0]
            if mid == 2: s.sendall(struct.pack(">IB", 1, 1))  # interested -> unchoke
            elif mid == 6:
                idx, beg, l = struct.unpack(">III", msg[1:13])
                if beg == 0: print("piece-request", idx, "t=%.2f" % (time.monotonic() - T0), flush=True)
                throttle(l)
                blk = data[idx*PL+beg: idx*PL+beg+l]
                s.sendall(struct.pack(">IBII", 9 + len(blk), 7, idx, beg) + blk)
    except Exception: pass
    finally: s.close()

T0 = time.monotonic()
ls = socket.socket(); ls.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
ls.bind(("127.0.0.1", a.port)); ls.listen(16)
open(os.path.join(a.workdir, "seeder.ready"), "w").write("ok")
print("seeding on", a.port, "rate KB/s", a.rate, flush=True)
while True:
    c, addr = ls.accept(); print("peer", addr, flush=True)
    threading.Thread(target=serve, args=(c,), daemon=True).start()
