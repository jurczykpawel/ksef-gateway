FROM node:26-slim@sha256:e6bedef217677b276c591795e169840edd9096dbf13f29df8ef8d1856b8820bc
WORKDIR /app

RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*

# Install app dependencies
COPY package.json package-lock.json ./
RUN npm ci --omit=dev

# Copy CIRFMF pdf-generator library source
COPY lib/src/ lib/src/
COPY lib/package.json lib/package.json
COPY lib/LICENSE /app/licenses/ksef-pdf-generator-LICENSE
COPY LICENSE THIRD_PARTY_NOTICES.md /app/licenses/

# Copy app source
COPY src/ src/
COPY tsconfig.json ./

# Commit of a published image, reported by /health; empty in local builds.
ARG GATEWAY_REVISION=
ENV GATEWAY_REVISION=$GATEWAY_REVISION

ENV NODE_ENV=production
ENV PORT=3000
USER node
EXPOSE 3000

# Use tsx for TypeScript runtime (handles imports from lib/src/)
CMD ["node", "--import", "tsx", "src/server.ts"]
