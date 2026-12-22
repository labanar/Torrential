#!/usr/bin/env bash
# Check 3.1: stream a torrent over loopback while it downloads. usage: check-3.1.sh <outdir>
set -u
OUT=$(mkdir -p "$1" && cd "$1" && pwd); REPO=$(cd "$(dirname "$0")/../.." && pwd)
HOST=http://127.0.0.1:5199; SEED=$OUT/seed
pgrep -x python3 | xargs -r kill; pgrep -x dotnet | xargs -r kill; sleep 1
rm -rf "$OUT/data" "$OUT/hls" "$SEED/Movie.2024.torrent"; mkdir -p "$OUT/data" "$OUT/hls"
setsid nohup python3 "$REPO/tools/loopback-seeder/seeder.py" "$SEED" --rate 400 --seconds 90 --port 6900 > "$OUT/seeder.log" 2>&1 < /dev/null &
APP_DATA_PATH=$OUT/data ASPNETCORE_URLS=$HOST setsid nohup dotnet run --project "$REPO/src/Torrential.Web" --no-launch-profile > "$OUT/web-host.log" 2>&1 < /dev/null &
for i in $(seq 90); do curl -s -o /dev/null $HOST/torrents && [ -f "$SEED/Movie.2024.torrent" ] && break; sleep 1; done
H=$(cat "$SEED/infohash.txt"); T=$OUT/curl-transcript.txt; : > $T
run() { echo "\$ $*" | tee -a $T; "$@" 2>&1 | tee -a $T; echo | tee -a $T; }
progress() { curl -s $HOST/torrents | python3 -c "import sys,json; d=json.load(sys.stdin)['data'][0]; print('progress=%.3f bytes=%d/%d'%(d['progress'],d['bytesDownloaded'],d['totalSizeBytes']))"; }
echo "# add torrent" | tee -a $T
run curl -s -X POST -F "File=@$SEED/Movie.2024.torrent" -F SelectedFileIds=0 -F SelectedFileIds=1 $HOST/torrents/add
for i in $(seq 50); do curl -s $HOST/torrents | grep -qi "$H" && break; sleep 0.2; done
for i in $(seq 50); do
  code=$(curl -s -o $OUT/prepare.json -w "%{http_code}" -X POST $HOST/stream/$H/prepare); [ "$code" = 200 ] && break; sleep 0.2
done
echo "\$ curl -s -X POST $HOST/stream/$H/prepare  -> $code" | tee -a $T; cat $OUT/prepare.json | tee -a $T; echo | tee -a $T
echo "# poll status until bufferReady" | tee -a $T
for i in $(seq 100); do
  s=$(curl -s $HOST/stream/$H/status); p=$(progress 2>/dev/null)
  echo "$(date +%T.%N | cut -c1-12) $s $p" | tee -a $T
  echo "$s" | grep -q '"bufferReady":true' && break; sleep 0.5
done
echo "# download progress at ready: $p" | tee -a $T
run curl -s -D - -o $OUT/hls/master.m3u8 -w "master.m3u8 http=%{http_code} time=%{time_total}s\n" $HOST/stream/$H/master.m3u8
run cat $OUT/hls/master.m3u8
run curl -s -o $OUT/hls/media.m3u8 -w "media.m3u8 http=%{http_code}\n" $HOST/stream/$H/media.m3u8
run cat $OUT/hls/media.m3u8
run curl -s -o $OUT/hls/subtitle-0.vtt -w "subtitles/0.vtt http=%{http_code}\n" $HOST/stream/$H/subtitles/0.vtt
run cat $OUT/hls/subtitle-0.vtt
echo "# ffprobe on master URL" | tee -a $T
ffprobe -v error -show_entries stream=index,codec_type,codec_name:stream_tags=language,title -of compact $HOST/stream/$H/master.m3u8 2>&1 | tee $OUT/ffprobe-output.txt | tee -a $T
echo "# subtitle track probe of subtitle playlist group" >> $T
ffprobe -v error -show_entries stream=codec_type,codec_name -of compact $HOST/stream/$H/subtitles/0.vtt 2>&1 | tee -a $OUT/ffprobe-output.txt | tee -a $T
echo "# progress before far segment: $(progress)" | tee -a $T
N=$(grep -c '^segments/' $OUT/hls/media.m3u8); echo "segments listed now: $N" | tee -a $T
FAR=$(python3 -c "print('seg_%05d.ts' % 20)")
run curl -s -o $OUT/hls/$FAR -w "far segment $FAR http=%{http_code} size=%{size_download} time=%{time_total}s\n" $HOST/stream/$H/segments/$FAR
echo "# progress after far segment: $(progress)" | tee -a $T
run ffprobe -v error -show_entries stream=codec_type,codec_name -of compact $OUT/hls/$FAR
echo "# wait for completion" | tee -a $T
for i in $(seq 120); do p=$(progress); echo "$p" | grep -q "progress=1.000" && break; sleep 1; done
echo "# final: $p" | tee -a $T
run curl -s -o $OUT/hls/media-final.m3u8 -w "final media.m3u8 http=%{http_code}\n" $HOST/stream/$H/media.m3u8
run cmp "$SEED/content/Movie.2024/Movie.2024.mkv" "$(find $OUT/data -name '*.mkv' | head -1)"
find $OUT/data -type f | tee -a $T
