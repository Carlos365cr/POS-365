FROM node:24-bookworm-slim

ENV NODE_ENV=production \
    PUPPETEER_SKIP_DOWNLOAD=true \
    PUPPETEER_EXECUTABLE_PATH=/usr/bin/chromium \
    POS365_WHATSAPP_DATA=/data \
    HOME=/tmp/pos365

RUN apt-get update && apt-get install -y --no-install-recommends \
    chromium chromium-sandbox ca-certificates fonts-liberation tini util-linux \
    && test -x /usr/lib/chromium/chrome-sandbox \
    && test -u /usr/lib/chromium/chrome-sandbox \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data /app && chown node:node /data /app
WORKDIR /app
COPY --chown=node:node package.json ./
USER node
# Top-level versions are pinned. A deployment build needs registry access.
RUN npm install --omit=dev --no-audit --no-fund
COPY --chown=node:node *.mjs ./

# One process owns the persistent session. A restart releases the OS lock.
ENTRYPOINT ["/usr/bin/tini", "-g", "--"]
CMD ["flock", "--nonblock", "--conflict-exit-code", "73", "/data/service.lock", "node", "runner.mjs"]
