FROM codercom/code-server@sha256:d79d40986afbbfc859d9879536f3e22f03135b69886d378b54067ab3a5d50d1f

USER root
ADD --chown=0:0 cpython.tar.gz /opt/whaledeck/
COPY --chown=0:0 extensions/ /usr/lib/code-server/lib/vscode/extensions/
RUN set -eu; \
    python=/opt/whaledeck/python/bin/python3; \
    extension=/usr/lib/code-server/lib/vscode/extensions/ms-python.debugpy; \
    install -d -m 0755 "$extension/.noConfigDebugAdapterEndpoints"; \
    printf '%s\n' "$extension/bundled/libs" > /opt/whaledeck/python/lib/python3.13/site-packages/whaledeck-debugpy.pth; \
    ln -s "$python" /usr/local/bin/python3; \
    /usr/local/bin/python3 -c 'import debugpy, sys; assert sys.version_info[:3] == (3, 13, 18); print(debugpy.__version__)'

USER 1000
