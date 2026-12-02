#!/bin/sh
set -u

SOURCE="${RADIO_HLS_SOURCE:-http://relay:8000/live/}"
OUT="${RADIO_HLS_DIR:-/hls}"

mkdir -p "$OUT"

while true; do
    rm -f "$OUT"/radio-*.ts "$OUT"/radio.m3u8 "$OUT"/*.tmp

    ffmpeg -hide_banner -loglevel warning -nostdin \
        -reconnect 1 -reconnect_streamed 1 -reconnect_delay_max 5 -rw_timeout 15000000 \
        -i "$SOURCE" \
        -vn -c:a aac -b:a 128k -ar 48000 -ac 2 \
        -f hls -hls_time 2 -hls_list_size 6 \
        -hls_flags delete_segments+program_date_time+independent_segments+temp_file \
        -hls_start_number_source epoch \
        -hls_segment_filename "$OUT/radio-%d.ts" \
        "$OUT/radio.m3u8"

    sleep 2
done
