ARG SDK=mcr.microsoft.com/dotnet/sdk@sha256:0d99ebf1ccad15037b5c98c9fe8979d6b8dbac23812feae2277a0b277b5c5ffa
ARG BASE=mcr.microsoft.com/dotnet/aspnet@sha256:d5633778c754e89a386882eddf8dbee6942447a8a4b8267c19cf1e1158d0b0ac
FROM ${SDK} AS compiler
WORKDIR /src
COPY Packing.csproj Program.cs ./
RUN dotnet publish -c Release -o /out --no-self-contained -p:DebugType=None -p:RestoreSources=/src
FROM ${BASE}
WORKDIR /app
COPY --from=compiler /out/ ./
COPY public/ ./public/
ENV DOTNET_EnableDiagnostics=0
USER 1000:1000
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=4s --start-period=5s --retries=3 CMD ["dotnet","Packing.dll","--health"]
ENTRYPOINT ["dotnet","Packing.dll"]
