FROM 1jlddiirq5at1e3bd0-mcr.xuanyuan.run/dotnet/sdk@sha256:0d99ebf1ccad15037b5c98c9fe8979d6b8dbac23812feae2277a0b277b5c5ffa AS sdk
FROM codercom/code-server@sha256:d79d40986afbbfc859d9879536f3e22f03135b69886d378b54067ab3a5d50d1f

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
