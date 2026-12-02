FROM alpine:3.20

RUN apk add --no-cache ffmpeg

COPY run.sh /usr/local/bin/radio-hls

RUN chmod 0755 /usr/local/bin/radio-hls

ENTRYPOINT ["/usr/local/bin/radio-hls"]
