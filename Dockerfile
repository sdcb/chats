FROM mcr.microsoft.com/dotnet/sdk:10.0.404-noble AS build
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev && rm -rf /var/lib/apt/lists/*
WORKDIR /repo
COPY global.json .
COPY src/Chats.Transport/Chats.Transport.csproj src/Chats.Transport/
COPY src/Chats/Runtime.props src/Chats/Chats.csproj src/Chats/
RUN dotnet restore src/Chats -r linux-x64 -s https://api.nuget.org/v3/index.json

FROM ubuntu:24.04 AS runtime
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates libstdc++6 zlib1g && rm -rf /var/lib/apt/lists/* && install -d -o 1654 -g 1654 /data
FROM node:24-alpine AS web
WORKDIR /web
COPY src/web/package*.json .
RUN npm ci --no-audit --no-fund
COPY src/web .
RUN npm run build

FROM build AS publish
COPY src/Chats.Transport src/Chats.Transport
COPY src/Chats src/Chats
COPY --from=web /web/src/capability-definitions.json src/web/src/capability-definitions.json
COPY --from=web /web/dist src/web/dist
RUN dotnet publish src/Chats -c Release -r linux-x64 --no-restore -p:BuildFrontend=false -p:EmbedFrontend=true -o /out

FROM runtime AS final
COPY --from=publish /out/chats /usr/local/bin/chats
ENV CHATS_DATA=/data ASPNETCORE_URLS=http://0.0.0.0:5000
USER 1654:1654
WORKDIR /data
EXPOSE 5000
ENTRYPOINT ["/usr/local/bin/chats"]
