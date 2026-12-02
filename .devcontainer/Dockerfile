FROM node:26.14.0-bookworm AS node

FROM mcr.microsoft.com/dotnet/sdk:9.0.321-bookworm-slim

USER root

RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        bash \
        git \
        curl \
        ca-certificates \
        ripgrep \
        jq \
        unzip \
        procps \
        less \
        nano \
    && rm -rf /var/lib/apt/lists/*

# Node.js and npm
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=node /usr/local/lib/node_modules /usr/local/lib/node_modules

RUN ln -s /usr/local/lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm \
    && ln -s /usr/local/lib/node_modules/npm/bin/npx-cli.js /usr/local/bin/npx \
    && npm install -g npm@11.21.3

# Claude Code
RUN npm install -g @anthropic-ai/claude-code

# Non-root user
RUN useradd --create-home --shell /bin/bash developer \
    && mkdir -p /workspace /home/developer/.claude \
    && chown -R developer:developer /workspace /home/developer

ENV HOME=/home/developer
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1
ENV DOTNET_NOLOGO=1

USER developer

WORKDIR /workspace

CMD ["sleep", "infinity"]