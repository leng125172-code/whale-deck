FROM codercom/code-server@sha256:d79d40986afbbfc859d9879536f3e22f03135b69886d378b54067ab3a5d50d1f

USER root
ADD --chown=0:0 js-debug-dap-v1.140.1.tar.gz /opt/whaledeck/
RUN set -eu; \
    ln -s /usr/lib/code-server/lib/node /usr/local/bin/node; \
    test "$(node --version)" = v24.22.1; \
    test -f /opt/whaledeck/js-debug/LICENSE; \
    node --check /opt/whaledeck/js-debug/src/dapDebugServer.js

USER 1000
