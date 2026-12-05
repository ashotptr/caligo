FROM debian:bookworm-slim AS build

ARG ANGELIC_REPO=https://github.com/ashotptr/AngelicKernel.git
ARG ANGELIC_COMMIT=c72be3d0d0e170cc814df6f6b12f902a23f35241

RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates git build-essential nasm gnu-efi binutils qemu-utils \
 && rm -rf /var/lib/apt/lists/*

WORKDIR /src

RUN git init -q . \
 && git remote add origin "$ANGELIC_REPO" \
 && git fetch -q --depth 1 origin "$ANGELIC_COMMIT" \
 && git checkout -q FETCH_HEAD \
 && test "$(git rev-parse HEAD)" = "$ANGELIC_COMMIT" \
 && make -j2 \
 && mkdir -p /out/esp/EFI/BOOT \
 && cp unikernel.efi /out/esp/EFI/BOOT/BOOTX64.EFI

FROM debian:bookworm-slim

RUN apt-get update \
 && apt-get upgrade -y \
 && apt-get install -y --no-install-recommends qemu-system-x86 ovmf \
 && rm -rf /var/lib/apt/lists/* \
 && useradd --system --uid 10001 --home-dir /nonexistent --shell /usr/sbin/nologin angelic

COPY --from=build /out/esp /opt/angelic/esp
COPY run.sh /usr/local/bin/angelic

RUN chmod 0755 /usr/local/bin/angelic

USER angelic

HEALTHCHECK --interval=10s --timeout=3s --start-period=120s --retries=3 \
  CMD grep -q 'server tls context ready' /tmp/serial.log && ! grep -q 'halting' /tmp/serial.log

ENTRYPOINT ["/usr/local/bin/angelic"]
