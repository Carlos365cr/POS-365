FROM node:24-bookworm-slim

ENV NODE_ENV=production POS365_WHATSAPP_DATA=/data

RUN apt-get update && apt-get install -y --no-install-recommends \
    ca-certificates tini util-linux \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data /app && chown node:node /data /app
WORKDIR /app
COPY --chown=node:node package.json ./
USER node
# Top-level versions are pinned. A deployment build needs registry access.
RUN npm install --omit=dev --omit=peer --ignore-scripts --no-audit --no-fund \
    && node --input-type=module -e "await import('baileys'); await import('qrcode');"
COPY --chown=node:node *.mjs ./

# One process owns the persistent session. A restart releases the OS lock.
ENTRYPOINT ["/usr/bin/tini", "-g", "--"]
CMD ["flock", "--nonblock", "--conflict-exit-code", "73", "/data/service.lock", "node", "runner.mjs"]
