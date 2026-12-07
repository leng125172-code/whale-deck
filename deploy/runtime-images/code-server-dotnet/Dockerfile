FROM 1jlddiirq5at1e3bd0-mcr.xuanyuan.run/dotnet/sdk@sha256:0d99ebf1ccad15037b5c98c9fe8979d6b8dbac23812feae2277a0b277b5c5ffa AS sdk
FROM codercom/code-server@sha256:d79d40986afbbfc859d9879536f3e22f03135b69886d378b54067ab3a5d50d1f AS dotnet-base

USER root
COPY --from=sdk --chown=0:0 /usr/share/dotnet/ /usr/share/dotnet/
COPY --from=sdk --chown=0:0 /usr/lib/x86_64-linux-gnu/libicudata.so.74* /usr/lib/x86_64-linux-gnu/libicui18n.so.74* /usr/lib/x86_64-linux-gnu/libicuuc.so.74* /usr/lib/x86_64-linux-gnu/
COPY --from=sdk --chown=0:0 /usr/share/doc/libicu74/copyright /usr/share/doc/libicu74/copyright
ADD --chown=0:0 netcoredbg.tar.gz /usr/lib/code-server/lib/vscode/extensions/whaledeck.dotnet-debug/
COPY --chown=0:0 --chmod=0644 extension/package.json netcoredbg.LICENSE /usr/lib/code-server/lib/vscode/extensions/whaledeck.dotnet-debug/
RUN set -eu; \
    ln -s /usr/share/dotnet/dotnet /usr/local/bin/dotnet; \
    test -r /usr/lib/x86_64-linux-gnu/libicuuc.so.74; \
    dotnet --list-sdks | grep -F '10.0.402 '; \
    /usr/lib/code-server/lib/vscode/extensions/whaledeck.dotnet-debug/netcoredbg/netcoredbg --version

USER 1000

FROM node@sha256:e1582112fb9f152ed38eefcd712efc93fee1becb519fdfa57574d5e07eaa5e7d AS npm

FROM dotnet-base AS fullstack
USER root
COPY --from=npm --chown=0:0 /usr/local/lib/node_modules/npm/ /usr/local/lib/node_modules/npm/
ADD --chown=0:0 js-debug-dap-v1.140.1.tar.gz /opt/whaledeck/
RUN set -eu; \
    ln -s /usr/lib/code-server/lib/node /usr/local/bin/node; \
    ln -s ../lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm; \
    ln -s ../lib/node_modules/npm/bin/npx-cli.js /usr/local/bin/npx; \
    test "$(node --version)" = v24.22.1; \
    npm --version; \
    test -r /usr/local/lib/node_modules/npm/LICENSE; \
    test -r /opt/whaledeck/js-debug/LICENSE; \
    node --check /opt/whaledeck/js-debug/src/dapDebugServer.js
USER 1000

FROM dotnet-base AS dotnet
