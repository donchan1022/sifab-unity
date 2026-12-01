FROM node:22.23.4-bookworm-slim@sha256:4b150b48b4116e2a22f2c39cc27025fbf4f153e2078fd3b14d159fdb5c7279da AS build
WORKDIR /build
COPY observatory/package.json observatory/package-lock.json ./
RUN npm ci --ignore-scripts --no-audit --no-fund
COPY observatory/src ./src
RUN ./node_modules/.bin/esbuild src/live.ts --bundle --platform=node --format=esm --outfile=live.mjs

FROM python:3.12.13-slim-bookworm@sha256:4766d8b510c428e595d74b9cc5bbb2fae8e26316fffb4adc89908d79aacd58a2
WORKDIR /app
COPY --from=build /usr/local/bin/node /usr/local/bin/node
COPY --from=build /build/live.mjs ./observatory/live.mjs
COPY requirements.txt ./
RUN python -m venv /opt/venv \
    && /opt/venv/bin/pip install --no-cache-dir --require-hashes -r requirements.txt
COPY observatory/LICENSE ./observatory/LICENSE
COPY Assets ./Assets
COPY Tools ./Tools
USER 10002:10002
EXPOSE 8790
ENTRYPOINT ["node", "/app/Tools/fab-live.mjs"]
